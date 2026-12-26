using System;
using System.Collections.Generic;
using System.Text.Json;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

/// <summary>
/// A named reason one country holds an opinion of another: `common/opinion_modifiers`.
///
/// Opinion was a single number that two buttons moved by twelve and eighteen, and a
/// declaration of war slammed to minus sixty. It had no memory of why, so nothing could
/// explain it to the player, and nothing forgot: a war fought in 2024 held a country at
/// minus sixty in 2124, while a decade of patient diplomacy read exactly the same as a
/// bribe paid last Tuesday.
///
/// Paradox settled this a long time ago and the answer is worth copying. An opinion is the
/// sum of remembered reasons; a reason has a name, a size, a lifetime and whether it fades.
/// The number the player sees is then explicable - and, being data, a mod can decide that
/// its world holds grudges longer.
/// </summary>
public readonly record struct OpinionModifierDefinition(
    string Id, string Name, float Opinion, int Days, bool Decays, int MaxStacks, bool ThirdParty = false);

public static class OpinionCatalog
{
    private static readonly Dictionary<string, OpinionModifierDefinition> Definitions =
        new(StringComparer.OrdinalIgnoreCase);

    static OpinionCatalog() => ResetCatalog();

    public static int Count => Definitions.Count;

    public static IEnumerable<OpinionModifierDefinition> All => Definitions.Values;

    public static OpinionModifierDefinition? Find(string id) =>
        TryFind(id, out var definition) ? definition : null;

    // Hot loops consume the definition directly instead of wrapping and unwrapping
    // the whole record for every reason. Keep the same empty-ID and mod semantics.
    internal static bool TryFind(string id, out OpinionModifierDefinition definition)
    {
        if (!string.IsNullOrEmpty(id)) return Definitions.TryGetValue(id, out definition);
        definition = default;
        return false;
    }

    public static void ResetCatalog()
    {
        Definitions.Clear();
        foreach (var document in GameDataLoader.DataDocuments("common", "opinion_modifiers"))
            using (document)
                Merge(document.RootElement, null);
    }

    /// <summary>Layer one package's opinion modifiers over what is already loaded.</summary>
    public static void Merge(JsonElement root, List<string> errors)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            errors?.Add("opinion_modifiers: expected an object of named reasons");
            return;
        }

        foreach (var entry in root.EnumerateObject())
        {
            var value = entry.Value;
            if (value.ValueKind != JsonValueKind.Object)
            {
                errors?.Add($"opinion_modifiers: '{entry.Name}' is not a declaration");
                continue;
            }
            if (GameDataLoader.IsRemoved(value, $"common/opinion_modifiers:{entry.Name}"))
            {
                Definitions.Remove(entry.Name);
                continue;
            }
            if (!value.TryGetProperty("opinion", out var opinion) || !opinion.TryGetSingle(out var weight))
            {
                errors?.Add($"opinion_modifiers: '{entry.Name}' says nothing about opinion");
                continue;
            }

            var known = Find(entry.Name);
            Definitions[entry.Name] = new OpinionModifierDefinition(
                entry.Name,
                value.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                    ? name.GetString()
                    : known?.Name ?? entry.Name,
                weight,
                value.TryGetProperty("days", out var days) && days.TryGetInt32(out var lifetime)
                    ? Math.Max(0, lifetime)
                    : known?.Days ?? 0,
                value.TryGetProperty("decays", out var fades) &&
                fades.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? fades.GetBoolean()
                    : known?.Decays ?? true,
                value.TryGetProperty("max_stacks", out var stacks) && stacks.TryGetInt32(out var limit)
                    ? Math.Max(1, limit)
                    : known?.MaxStacks ?? 1,
                value.TryGetProperty("third_party", out var watched) &&
                watched.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? watched.GetBoolean()
                    : known?.ThirdParty ?? false);
        }
    }
}

/// <summary>One reason, as this pair of countries currently holds it.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(OpinionReasonConverter))]
public sealed class OpinionReason
{
    public string Id = "";
    public int GrantedDay;

    /// <summary>Zero or less means it is held for good.</summary>
    public int ExpiresDay;

    /// <summary>How many times it has happened - a second denunciation stings again.</summary>
    public int Stacks = 1;

    /// <summary>
    /// How strongly, for reasons that come in degrees. Fear of a neighbour twice your size
    /// is the same reason as fear of one slightly bigger, felt harder; a declaration of war
    /// is not, and leaves this at one.
    /// </summary>
    public float Scale = 1f;
}

public static class OpinionSystem
{
    /// <summary>
    /// Remember something. A reason that is already held is refreshed rather than doubled,
    /// up to whatever the declaration allows - so a country that denounces you five times
    /// in a week has said one thing five times, not five things.
    /// </summary>
    public static void Remember(Campaign campaign, DiplomaticRelation relation, string id,
        float scale = 1f) =>
        Remember(campaign, relation, id, scale, settle: true);

    internal static void Remember(Campaign campaign, DiplomaticRelation relation, string id,
        float scale, bool settle)
    {
        if (!OpinionCatalog.TryFind(id, out var item) || relation is null) return;

        OpinionReason held = null;
        foreach (var reason in relation.Reasons)
            if (string.Equals(reason.Id, id, StringComparison.OrdinalIgnoreCase)) { held = reason; break; }
        WriteReason(campaign, relation, item, scale, held, settle);
    }

    // Only the live commit pass supplies the first matching reason, never a worker's
    // earlier view of the pair. A null match means this reason must be appended.
    internal static void RememberStanding(Campaign campaign, DiplomaticRelation relation, string id,
        float scale, OpinionReason held)
    {
        if (!OpinionCatalog.TryFind(id, out var item)) return;
        // The weekly scan cache is empty after loading. Rechecking an unchanged permanent
        // condition must not turn the first scan after a save into a new grant.
        if (held is { ExpiresDay: 0, Stacks: 1 } && held.Scale == scale && item.Days == 0 && item.MaxStacks == 1)
            return;
        WriteReason(campaign, relation, item, scale, held, settle: false);
    }

    private static void WriteReason(Campaign campaign, DiplomaticRelation relation,
        in OpinionModifierDefinition item, float scale, OpinionReason held, bool settle)
    {
        // Whether this is the first time it has been held - asked of the list, not of the day.
        // The old test was `GrantedDay == 0`, which is also exactly what "never granted" looks
        // like, so a reason first remembered on the opening day of the campaign carried a
        // GrantedDay of zero and its first repetition was silently swallowed. Forgetting a reason
        // and remembering it again is a first time as well, which is what makes a pact broken,
        // forgiven and broken again count as twice.
        var fresh = held is null;
        if (fresh)
        {
            held = new OpinionReason { Id = item.Id };
            relation.Reasons.Add(held);
        }
        // A standing condition is refreshed, not repeated: a border shared for ten years is one
        // border. Only reasons the declaration says can happen again count up at all.
        held.GrantedDay = campaign.ElapsedDays;
        held.ExpiresDay = item.Days > 0 ? campaign.ElapsedDays + item.Days : 0;
        held.Scale = scale;
        if (item.MaxStacks > 1 && !fresh) held.Stacks = Math.Min(item.MaxStacks, held.Stacks + 1);
        if (held.Stacks < 1) held.Stacks = 1;
        if (settle) Settle(campaign, relation);
    }

    /// <summary>Forget a reason outright - a pact torn up stops being worth anything at once.</summary>
    public static void Forget(Campaign campaign, DiplomaticRelation relation, string id) =>
        Forget(campaign, relation, id, settle: true);

    internal static bool Forget(Campaign campaign, DiplomaticRelation relation, string id, bool settle)
    {
        if (relation is null) return false;
        // By hand, and only settling when something actually went. RemoveAll takes a
        // predicate that captures the id, so it allocated a closure every time - and every
        // country tells the diplomacy pass to forget two or three things about each of its
        // neighbours every week, which came to eight megabytes of closures a simulated
        // year for a list that is usually empty.
        var removed = false;
        for (var index = relation.Reasons.Count - 1; index >= 0; index--)
        {
            if (!string.Equals(relation.Reasons[index].Id, id, StringComparison.OrdinalIgnoreCase)) continue;
            relation.Reasons.RemoveAt(index);
            removed = true;
        }
        if (removed && settle) Settle(campaign, relation);
        return removed;
    }

    /// <summary>Whether a relation currently holds a specific opinion modifier reason.</summary>
    public static bool Has(DiplomaticRelation relation, string id)
    {
        if (relation?.Reasons is null) return false;
        for (var index = 0; index < relation.Reasons.Count; index++)
            if (string.Equals(relation.Reasons[index].Id, id, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>What one reason is worth today, having faded for as long as it has been held.</summary>
    public static float Weight(Campaign campaign, OpinionReason reason)
    {
        return OpinionCatalog.TryFind(reason.Id, out var item) ? WeightOf(campaign, reason, item) : 0f;
    }

    private static float WeightOf(Campaign campaign, OpinionReason reason, in OpinionModifierDefinition item)
    {
        var value = item.Opinion * Math.Max(1, reason.Stacks) * (reason.Scale <= 0f ? 1f : reason.Scale);
        if (!item.Decays || item.Days <= 0 || reason.ExpiresDay <= 0) return value;

        var life = Math.Max(1, reason.ExpiresDay - reason.GrantedDay);
        var left = Math.Max(0, reason.ExpiresDay - campaign.ElapsedDays);
        return value * (left / (float)life);
    }

    /// <summary>
    /// Add up what a country currently holds against another, and record the parts.
    ///
    /// The breakdown is filled at the same time, because an opinion nobody can account for
    /// is the thing this replaced - the player used to read a number with no story behind
    /// it and no way to find one.
    /// </summary>
    internal static float GrievanceWeight(Campaign campaign, DiplomaticRelation relation)
    {
        if (campaign is null || relation is null || relation.Reasons.Count == 0) return 0f;
        var sum = 0f;
        for (var i = 0; i < relation.Reasons.Count; i++)
        {
            var reason = relation.Reasons[i];
            if (!OpinionCatalog.TryFind(reason.Id, out var item)) continue;
            var w = WeightOf(campaign, reason, item);
            if (w < 0f) sum += -w;
        }
        return sum;
    }

    // Shared by individual settles and batch packing. A stale dispute index can only
    // cost a scan. Never use it to rule out a claim after an ownership change.
    internal static bool ClaimTerms(Campaign campaign, Nation left, Nation right,
        TerritorialDisputeIndex disputes, bool useDisputes, out float wLeft, out float wRight, out float bonus)
    {
        wLeft = wRight = bonus = 0f;
        var leftClaim = false;
        var rightClaim = false;
        if (!useDisputes || disputes.MayHaveDispute(left.Id, right.Id))
            wLeft = ClaimTerm(campaign, left, right, out leftClaim);
        if (!useDisputes || disputes.MayHaveDispute(right.Id, left.Id))
            wRight = ClaimTerm(campaign, right, left, out rightClaim);
        if (leftClaim || rightClaim)
            bonus = Math.Clamp(campaign.Defines.TerritorialClaimWeight, 0f, 1f) * 0.35f;
        return wLeft != 0f || wRight != 0f;
    }

    private static float ClaimTerm(Campaign campaign, Nation claimant, Nation holder, out bool populatedClaim)
    {
        var weight = LostLands.Weight(campaign, claimant, holder, out populatedClaim, out var homeland);
        return populatedClaim ? MathF.Max(0.25f, weight) : homeland ? 0.50f : 0f;
    }

    internal static void StandingClaimAndCycle(Campaign campaign, Nation leftNation, Nation rightNation,
        out float claimFriction, out float geopolitics)
    {
        claimFriction = 0f;
        geopolitics = 0f;
        if (campaign is null || leftNation is null || rightNation is null || leftNation.Id == rightNation.Id) return;

        var disputes = campaign.Caches.TerritorialDisputes;
        if (ClaimTerms(campaign, leftNation, rightNation, disputes, disputes.IsActiveFor(campaign),
                out var wLeft, out var wRight, out var claimBonus))
        {
            var intensity = Math.Clamp(MathF.Max(wLeft, wRight) + MathF.Min(wLeft, wRight) * 0.5f + claimBonus, 0f, 1f);
            claimFriction = -(22f + 13f * intensity);
        }

        var ramp = M.Clamp01((campaign.ElapsedDays - 365f) / 1095f);
        if (ramp > 0f)
        {
            geopolitics = GeopoliticalCycle.BilateralRealignmentBias(campaign, leftNation, rightNation) * 18f * ramp;
            var greatPowers = AllianceSystem.GreatPowers(campaign);
            if (greatPowers.Contains(leftNation.Id) && greatPowers.Contains(rightNation.Id))
            {
                var distance = PoliticsCore.IdeologicalDistance(leftNation, rightNation);
                geopolitics -= (8f + 10f * MathF.Min(1f, distance)) * ramp;
            }
        }
    }

    public static void Settle(Campaign campaign, DiplomaticRelation relation) =>
        Settle(campaign, relation, out _, out _, out _);

    /// <summary>
    /// The same settle, handing back the three terms it read from the two countries as they
    /// stand - politics, declared identity, public reputation. The weekly diplomacy scan
    /// stamps each pair with exactly these, and used to work all three out a second time
    /// the moment this returned.
    /// </summary>
    internal static void Settle(Campaign campaign, DiplomaticRelation relation,
        out float politics, out float identity, out float social) =>
        Settle(campaign, relation, true, out politics, out identity, out social, out _, out _);

    internal static void Settle(Campaign campaign, DiplomaticRelation relation,
        out float politics, out float identity, out float social, out float claims, out float geopolitics) =>
        Settle(campaign, relation, true, out politics, out identity, out social, out claims, out geopolitics);

    internal static void Settle(Campaign campaign, DiplomaticRelation relation, bool explain) =>
        Settle(campaign, relation, explain, out _, out _, out _, out _, out _);

    internal static void Settle(Campaign campaign, DiplomaticRelation relation, bool explain,
        out float politics, out float identity, out float social, out float claims, out float geopolitics)
    {
        politics = identity = social = claims = geopolitics = 0f;
        if (relation is null) return;
        Explain(campaign, relation, true, out politics, out identity, out social, out claims, out geopolitics,
            explain, ReasonPass.Settle);
    }

    /// <summary>
    /// Fast non-explaining settle for AI pairs whose five continuous additives were already
    /// evaluated by the batched weekly diplomacy precheck kernel. Operation order is identical
    /// to <see cref="Explain"/> with <c>explain: false</c>.
    /// </summary>
    internal static void SettleWithAdditives(Campaign campaign, DiplomaticRelation relation,
        float politics, float identity, float social, float claims, float geopolitics)
    {
        if (relation is null) return;
        var (total, witnessedAgainst, witnessedFor) = ReadReasons(campaign, relation, ReasonPass.Settle, explain: false);
        var sway = ForeignSway.OpinionTerm(relation);
        if (sway != 0f) total += sway;
        var floor = MathF.Min(0f, campaign.Defines.ThirdPartyOpinionFloor);
        if (witnessedAgainst < floor) total += floor - witnessedAgainst;
        var ceiling = MathF.Max(0f, campaign.Defines.ThirdPartyOpinionCeiling);
        if (witnessedFor > ceiling) total -= witnessedFor - ceiling;
        if (MathF.Abs(politics) >= 0.05f) total += politics;
        if (identity >= 0.05f) total += identity;
        if (MathF.Abs(social) >= 0.05f) total += social;
        if (MathF.Abs(claims) >= 0.05f) total += claims;
        if (MathF.Abs(geopolitics) >= 0.05f) total += geopolitics;
        relation.Opinion = M.Clamp(total, -100f, 100f);
    }

    internal static void PruneInertReasons(Campaign campaign, DiplomaticRelation relation) =>
        ReadReasons(campaign, relation, ReasonPass.PruneOnly, explain: false);

    public static void Explain(Campaign campaign, DiplomaticRelation relation, bool updateOpinion = false) =>
        Explain(campaign, relation, updateOpinion, out _, out _, out _, out _, out _, true, ReasonPass.ExplainOnly);

    private enum ReasonPass { ExplainOnly, Settle, PruneOnly }

    // Keep survivors in their original order, including repeated references from saves.
    // UI explanations never edit the list. Long-campaign cleanup never changes a score.
    private static (float Total, float Against, float For) ReadReasons(Campaign campaign,
        DiplomaticRelation relation, ReasonPass pass, bool explain)
    {
        var prune = pass != ReasonPass.ExplainOnly;
        var score = pass != ReasonPass.PruneOnly;
        var today = prune ? campaign.ElapsedDays : 0;
        var reasons = relation.Reasons;
        if (reasons.Count == 0) return default;
        var kept = 0;
        var total = 0f;
        var witnessedAgainst = 0f;
        var witnessedFor = 0f;
        for (var index = 0; index < reasons.Count; index++)
        {
            var reason = reasons[index];
            if (prune && reason.ExpiresDay > 0 && reason.ExpiresDay <= today) continue;
            if (!OpinionCatalog.TryFind(reason.Id, out var item)) continue;
            if (prune && (item.Opinion == 0f || !float.IsFinite(reason.Scale))) continue;
            var fading = item.Decays && item.Days > 0 && reason.ExpiresDay > 0;
            var weight = score || fading ? WeightOf(campaign, reason, item) : 0f;
            var negligible = Math.Abs(weight) < 0.05f;
            if (prune)
            {
                // A tiny standing reason is still held. Only a fading one can expire early.
                if (fading && negligible) continue;
                if (kept != index) reasons[kept] = reason;
                kept++;
            }
            if (!score || negligible) continue;
            total += weight;
            if (item.ThirdParty)
            {
                if (weight < 0f) witnessedAgainst += weight; else witnessedFor += weight;
            }
            if (explain)
            {
                var name = item.Name ?? reason.Id;
                relation.OpinionDrivers.Add(reason.Stacks > 1 ? $"{name} (x{reason.Stacks})" : name, weight);
            }
        }

        if (prune && kept < reasons.Count) reasons.RemoveRange(kept, reasons.Count - kept);
        return (total, witnessedAgainst, witnessedFor);
    }

    private static void Explain(Campaign campaign, DiplomaticRelation relation, bool updateOpinion,
        out float politics, out float declared, out float reputation, out float claims, out float geopolitics,
        bool explain, ReasonPass pass)
    {
        politics = declared = reputation = claims = geopolitics = 0f;
        if (relation is null) return;
        if (explain) relation.OpinionDrivers.Begin("Opinion", "share");
        var (total, witnessedAgainst, witnessedFor) = ReadReasons(campaign, relation, pass, explain);

        // The presence each keeps in the other's country (ForeignSway, II.3.4): one number per pair,
        // written by the sway pass. Added where the batch adds it, to the sum of the reasons before
        // the bystanders' ceiling, so the two come to the same opinion.
        var sway = ForeignSway.OpinionTerm(relation);
        if (sway != 0f)
        {
            total += sway;
            if (explain && MathF.Abs(sway) >= 0.05f) relation.OpinionDrivers.Add(Loc.Get("opinion.sway_presence"), sway);
        }

        // What the two of them hold against each other as bystanders - a test, a coup, a bad
        // name, an attack on somebody else (modifiers declared `third_party`, OpinionWitnesses) -
        // adds up to so much and no further, either way. Each is already weighed by how much it
        // concerned the country that saw it; this is the ceiling over all of them together, so a
        // decade of watching somebody misbehave elsewhere ends in distrust, not in the hatred the
        // countries it actually wronged are entitled to. The correction is a line of its own on
        // the panel, so the player can see both what was remembered and what it came to.
        var floor = MathF.Min(0f, campaign.Defines.ThirdPartyOpinionFloor);
        if (witnessedAgainst < floor)
        {
            total += floor - witnessedAgainst;
            if (explain) relation.OpinionDrivers.Add(Loc.Get("Other countries' quarrels, beyond what concerns us"), floor - witnessedAgainst);
        }
        var ceiling = MathF.Max(0f, campaign.Defines.ThirdPartyOpinionCeiling);
        if (witnessedFor > ceiling)
        {
            total -= witnessedFor - ceiling;
            if (explain) relation.OpinionDrivers.Add(Loc.Get("Other countries' quarrels, beyond what concerns us"), ceiling - witnessedFor);
        }

        var leftNation = campaign.NationById(relation.A);
        var rightNation = campaign.NationById(relation.B);

        // What the two of them make of each other's politics.
        //
        // Not a remembered reason like the rest: nobody has to be told that a country
        // changed its government, because this is recomputed from what both countries are
        // right now. A reason would have to be issued on every change by every observer,
        // and would be wrong for everybody who was not watching.
        var affinity = PoliticsCore.Affinity(campaign, leftNation, rightNation);
        politics = affinity;
        if (MathF.Abs(affinity) >= 0.05f)
        {
            total += affinity;
            if (explain) relation.OpinionDrivers.Add(
                Loc.Get(affinity >= 0f ? "Politics we recognise" : "Politics we do not share"), affinity);
        }

        // What the two states say they are, over what their peoples are: one declared faith
        // or one declared people, read from both countries as they stand. Continuous, like
        // the politics above - a declaration made yesterday is already in today's number.
        var identity = StateIdentity.Affinity(campaign, leftNation, rightNation);
        declared = identity;
        if (identity >= 0.05f)
        {
            total += identity;
            if (explain) relation.OpinionDrivers.Add(Loc.Get("The same church, the same people"), identity);
        }

        var memory = SocialMemory.OpinionEffect(campaign, leftNation, rightNation);
        reputation = memory;
        if (MathF.Abs(memory) >= 0.05f)
        {
            total += memory;
            if (explain) relation.OpinionDrivers.Add(Loc.Get("Accumulated public reputation"), memory);
        }
        StandingClaimAndCycle(campaign, leftNation, rightNation, out claims, out geopolitics);
        if (MathF.Abs(claims) >= 0.05f)
        {
            total += claims;
            if (explain) relation.OpinionDrivers.Add(Loc.Get("Unresolved territorial claims"), claims);
        }
        if (MathF.Abs(geopolitics) >= 0.05f)
        {
            total += geopolitics;
            if (explain) relation.OpinionDrivers.Add(
                Loc.Get(geopolitics >= 0f ? "Geopolitical alignment" : "Geopolitical rivalry"), geopolitics);
        }
        if (updateOpinion) relation.Opinion = M.Clamp(total, -100f, 100f);
        if (explain) relation.OpinionDrivers.Settle(relation.Opinion, Loc.Get("aaa.ui.opinion_clamped"));
    }

    /// <summary>
    /// Let time work on every grudge in the world.
    ///
    /// Once a week rather than once a day: a linear fade over years does not move enough in
    /// twenty-four hours to be worth walking thirty thousand relations for, and the reasons
    /// that matter - a war, a pact - are settled the moment they happen anyway.
    /// </summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>
    /// How many of the day's relations are settled in one loop on the thread pool. Large on
    /// purpose: the pool's workers take a few hundred microseconds to arrive, and a loop of a
    /// thousand settles is over before they do (measured: no faster than one thread). The late
    /// save's nine thousand a day are one loop of some nine milliseconds' work.
    /// </summary>
    private const int SettleBatch = 16384;

    /// <summary>
    /// The relations of the day that are waiting to be settled, and the loop body that settles
    /// them, kept per campaign so that the pass allocates nothing for it.
    /// </summary>
    private const int KernelChunkSize = 256;

    private sealed class WorkerBatchScratch
    {
        public readonly List<(DiplomaticRelation Relation, Nation Left, Nation Right)> Pairs = new(KernelChunkSize);
        public readonly NativeOpinionReview.Pair[] Review = new NativeOpinionReview.Pair[KernelChunkSize];
        public readonly int[] ReasonStart = new int[KernelChunkSize];
        public readonly int[] ReasonCount = new int[KernelChunkSize];

        public readonly float[] LeftEcon = new float[KernelChunkSize];
        public readonly float[] LeftAuth = new float[KernelChunkSize];
        public readonly float[] RightEcon = new float[KernelChunkSize];
        public readonly float[] RightAuth = new float[KernelChunkSize];
        public readonly float[] EsteemAb = new float[KernelChunkSize];
        public readonly float[] EsteemBa = new float[KernelChunkSize];
        public readonly float[] ClaimLeft = new float[KernelChunkSize];
        public readonly float[] ClaimRight = new float[KernelChunkSize];
        public readonly float[] ClaimBonus = new float[KernelChunkSize];
        public readonly float[] BlocBias = new float[KernelChunkSize];
        public readonly float[] BaseReasonSum = new float[KernelChunkSize];
        public readonly float[] WitnessAgainst = new float[KernelChunkSize];
        public readonly float[] WitnessFor = new float[KernelChunkSize];
        public readonly float[] IdentityAffinity = new float[KernelChunkSize];
        public readonly float[] StrengthRatio = new float[KernelChunkSize];
        public readonly float[] FearReach = new float[KernelChunkSize];
        public readonly byte[] PairFlags = new byte[KernelChunkSize];
        public readonly float[] OutPolitics = new float[KernelChunkSize];
        public readonly float[] OutSocial = new float[KernelChunkSize];
        public readonly float[] OutClaims = new float[KernelChunkSize];
        public readonly float[] OutGeopolitics = new float[KernelChunkSize];
        public readonly float[] OutOpinion = new float[KernelChunkSize];
        public readonly float[] OutFear = new float[KernelChunkSize];

        public float[] BaseOpinion = new float[512];
        public int[] Stacks = new int[512];
        public float[] Scale = new float[512];
        public int[] GrantedDay = new int[512];
        public int[] ExpiresDay = new int[512];
        public int[] DecayDays = new int[512];
        public byte[] ReasonFlags = new byte[512];
        public bool[] ReasonThirdParty = new bool[512];
        public float[] OutWeight = new float[512];
        public byte[] OutPrune = new byte[512];

        public void EnsureReasonCapacity(int needed)
        {
            if (needed <= BaseOpinion.Length) return;
            var cap = BaseOpinion.Length * 2;
            if (cap < needed) cap = needed;
            Array.Resize(ref BaseOpinion, cap);
            Array.Resize(ref Stacks, cap);
            Array.Resize(ref Scale, cap);
            Array.Resize(ref GrantedDay, cap);
            Array.Resize(ref ExpiresDay, cap);
            Array.Resize(ref DecayDays, cap);
            Array.Resize(ref ReasonFlags, cap);
            Array.Resize(ref ReasonThirdParty, cap);
            Array.Resize(ref OutWeight, cap);
            Array.Resize(ref OutPrune, cap);
        }
    }

    [ThreadStatic]
    private static WorkerBatchScratch _workerScratch;

    private static void FlushSettleChunk(Campaign campaign, WorkerBatchScratch scratch,
        bool imagesEnabled, HashSet<int> greatPowers, TerritorialDisputeIndex disputes, bool useDisputes,
        SettleQueue queue = null)
    {
        var count = scratch.Pairs.Count;
        if (count == 0) return;

        var totalReasons = 0;
        for (var i = 0; i < count; i++)
        {
            var reasonCount = scratch.Pairs[i].Relation.Reasons.Count;
            scratch.ReasonStart[i] = totalReasons;
            scratch.ReasonCount[i] = reasonCount;
            totalReasons += reasonCount;
        }

        var today = campaign.ElapsedDays;
        if (totalReasons > 0)
        {
            var tPackReasons = KernelTelemetry.Begin();
            scratch.EnsureReasonCapacity(totalReasons);
            var cursor = 0;
            for (var i = 0; i < count; i++)
            {
                if (scratch.ReasonCount[i] == 0) continue;
                var reasons = scratch.Pairs[i].Relation.Reasons;
                for (var ri = 0; ri < reasons.Count; ri++)
                {
                    var reason = reasons[ri];
                    if (!OpinionCatalog.TryFind(reason.Id, out var item))
                    {
                        scratch.BaseOpinion[cursor] = 0f;
                        scratch.Stacks[cursor] = reason.Stacks;
                        scratch.Scale[cursor] = reason.Scale;
                        scratch.GrantedDay[cursor] = reason.GrantedDay;
                        scratch.ExpiresDay[cursor] = reason.ExpiresDay;
                        scratch.DecayDays[cursor] = 0;
                        scratch.ReasonFlags[cursor] = 0;
                        scratch.ReasonThirdParty[cursor] = false;
                    }
                    else
                    {
                        scratch.BaseOpinion[cursor] = item.Opinion;
                        scratch.Stacks[cursor] = reason.Stacks;
                        scratch.Scale[cursor] = reason.Scale;
                        scratch.GrantedDay[cursor] = reason.GrantedDay;
                        scratch.ExpiresDay[cursor] = reason.ExpiresDay;
                        scratch.DecayDays[cursor] = item.Days;
                        scratch.ReasonFlags[cursor] = (byte)(item.Decays ? 1 : 0);
                        scratch.ReasonThirdParty[cursor] = item.ThirdParty;
                    }
                    cursor++;
                }
            }
            KernelTelemetry.EndPack(KernelId.DipEvalReasonDecay, tPackReasons);

            NativeDiplomacyKernels.EvalReasonDecay(
                scratch.BaseOpinion.AsSpan(0, totalReasons),
                scratch.Stacks.AsSpan(0, totalReasons),
                scratch.Scale.AsSpan(0, totalReasons),
                scratch.GrantedDay.AsSpan(0, totalReasons),
                scratch.ExpiresDay.AsSpan(0, totalReasons),
                scratch.DecayDays.AsSpan(0, totalReasons),
                scratch.ReasonFlags.AsSpan(0, totalReasons),
                today,
                scratch.OutWeight.AsSpan(0, totalReasons),
                scratch.OutPrune.AsSpan(0, totalReasons));
        }

        var ramp = M.Clamp01((today - 365f) / 1095f);

        var review = queue?.Review;
        var tPackPairs = KernelTelemetry.Begin();
        for (var i = 0; i < count; i++)
        {
            var (relation, left, right) = scratch.Pairs[i];
            var reasons = relation.Reasons;
            var start = scratch.ReasonStart[i];
            var reasonCount = scratch.ReasonCount[i];
            var baseSum = 0f;
            var wAgainst = 0f;
            var wFor = 0f;
            if (reasonCount > 0)
            {
                var write = 0;
                for (var ri = 0; ri < reasonCount; ri++)
                {
                    var flatIdx = start + ri;
                    if (scratch.OutPrune[flatIdx] != 0) continue;
                    var weight = scratch.OutWeight[flatIdx];
                    if (Math.Abs(weight) >= 0.05f)
                    {
                        baseSum += weight;
                        if (scratch.ReasonThirdParty[flatIdx])
                        {
                            if (weight < 0f) wAgainst += weight;
                            else wFor += weight;
                        }
                    }
                    if (write != ri) reasons[write] = reasons[ri];
                    write++;
                }
                if (write < reasonCount) reasons.RemoveRange(write, reasonCount - write);
            }

            // The pair's sway term (ForeignSway.OpinionTerm) joins the reasons' sum here, as Explain adds it.
            var sway = ForeignSway.OpinionTerm(relation);
            if (sway != 0f) baseSum += sway;
            if (review is not null)
            {
                ref var row = ref scratch.Review[i];
                row.A = (uint)left.Id;
                row.B = (uint)right.Id;
                row.Ab = imagesEnabled ? SocialMemory.EsteemOf(left, right) : 0f;
                row.Ba = imagesEnabled ? SocialMemory.EsteemOf(right, left) : 0f;
                ClaimTerms(campaign, left, right, disputes, useDisputes, out row.Left, out row.Right, out row.Bonus);
                row.Base = baseSum;
                row.Against = wAgainst;
                row.Support = wFor;
            }
            else
            {
                scratch.BaseReasonSum[i] = baseSum;
                scratch.WitnessAgainst[i] = wAgainst;
                scratch.WitnessFor[i] = wFor;
                PackPair(i);
            }
        }
        KernelTelemetry.EndPack(review is not null ? KernelId.OpinionReview : KernelId.DipScorePairs, tPackPairs);
        // Keep the original scorer as a fallback. Do not rewind the reason pass:
        // expired entries have already been pruned exactly once.
        if (review is null || !review.TryScore(scratch.Review, count, scratch.OutOpinion))
        {
            if (review is not null)
            {
                review = null;
                for (int i = 0; i < count; i++)
                {
                    ref var row = ref scratch.Review[i];
                    scratch.BaseReasonSum[i] = row.Base;
                    scratch.WitnessAgainst[i] = row.Against;
                    scratch.WitnessFor[i] = row.Support;
                    PackPair(i);
                }
            }
            var defines = campaign.Defines;
            NativeDiplomacyKernels.ScorePairs(
                scratch.LeftEcon.AsSpan(0, count),
                scratch.LeftAuth.AsSpan(0, count),
                scratch.RightEcon.AsSpan(0, count),
                scratch.RightAuth.AsSpan(0, count),
                scratch.EsteemAb.AsSpan(0, count),
                scratch.EsteemBa.AsSpan(0, count),
                scratch.ClaimLeft.AsSpan(0, count),
                scratch.ClaimRight.AsSpan(0, count),
                scratch.ClaimBonus.AsSpan(0, count),
                scratch.BlocBias.AsSpan(0, count),
                scratch.BaseReasonSum.AsSpan(0, count),
                scratch.WitnessAgainst.AsSpan(0, count),
                scratch.WitnessFor.AsSpan(0, count),
                scratch.IdentityAffinity.AsSpan(0, count),
                scratch.StrengthRatio.AsSpan(0, count),
                scratch.FearReach.AsSpan(0, count),
                scratch.PairFlags.AsSpan(0, count),
                defines.IdeologyOpinionWeight,
                defines.SocialOpinionWeight,
                ramp,
                defines.ThirdPartyOpinionFloor,
                defines.ThirdPartyOpinionCeiling,
                scratch.OutPolitics.AsSpan(0, count),
                scratch.OutSocial.AsSpan(0, count),
                scratch.OutClaims.AsSpan(0, count),
                scratch.OutGeopolitics.AsSpan(0, count),
                scratch.OutOpinion.AsSpan(0, count),
                scratch.OutFear.AsSpan(0, count));
        }

        var tApplyPairs = KernelTelemetry.Begin();
        for (var i = 0; i < count; i++)
            scratch.Pairs[i].Relation.Opinion = scratch.OutOpinion[i];
        KernelTelemetry.EndApply(review is not null ? KernelId.OpinionReview : KernelId.DipScorePairs, tApplyPairs);

        scratch.Pairs.Clear();

        void PackPair(int i)
        {
            var (relation, left, right) = scratch.Pairs[i];
            // Empty reasons skip the decay work only. Reputation, claims, ideology and
            // this day's alignment can all move an opinion without any recorded reason.
            var leftIdeol = queue?.PreparedIdeology(relation.A) ?? PoliticsCore.IdeologyOf(left);
            var rightIdeol = queue?.PreparedIdeology(relation.B) ?? PoliticsCore.IdeologyOf(right);
            scratch.LeftEcon[i] = leftIdeol.Economic;
            scratch.LeftAuth[i] = leftIdeol.Authority;
            scratch.RightEcon[i] = rightIdeol.Economic;
            scratch.RightAuth[i] = rightIdeol.Authority;

            byte flags = 0;
            if (imagesEnabled)
            {
                flags |= NativeDiplomacyKernels.PairFlagImagesOn;
                scratch.EsteemAb[i] = SocialMemory.EsteemOf(left, right);
                scratch.EsteemBa[i] = SocialMemory.EsteemOf(right, left);
            }
            else
            {
                scratch.EsteemAb[i] = 0f;
                scratch.EsteemBa[i] = 0f;
            }

            if (ClaimTerms(campaign, left, right, disputes, useDisputes,
                    out scratch.ClaimLeft[i], out scratch.ClaimRight[i], out scratch.ClaimBonus[i]))
                flags |= NativeDiplomacyKernels.PairFlagClaimOrHome;

            if (ramp > 0f)
            {
                scratch.BlocBias[i] = GeopoliticalCycle.PairBias(campaign, left, right, queue?.Regime);
                if (greatPowers is not null && greatPowers.Contains(left.Id) && greatPowers.Contains(right.Id))
                    flags |= NativeDiplomacyKernels.PairFlagBothGp;
            }
            else
            {
                scratch.BlocBias[i] = 0f;
            }

            scratch.IdentityAffinity[i] = StateIdentity.Affinity(campaign, left, right);
            scratch.StrengthRatio[i] = 1f;
            scratch.FearReach[i] = 0f;
            scratch.PairFlags[i] = flags;
        }
    }

    private sealed class SettleQueue
    {
        public readonly Campaign Campaign;
        public readonly List<DiplomaticRelation> Waiting = new();
        public readonly Action<int, int> SettleRange;
        public bool ImagesEnabled;
        public HashSet<int> GreatPowers;
        public AiStatecraft.DiplomaticLodSnapshot LodSnapshot;
        public TerritorialDisputeIndex Disputes;
        public bool UseDisputes;
        public GlobalEraRegime? Regime;
        public IdeologyDefinition[] Ideologies = Array.Empty<IdeologyDefinition>();

        // Only valid from preparation through the synchronous ForRange below. No
        // assumption about a country's tag, government or wars survives a yield.
        private readonly NativeOpinionReview _snapshot = new();
        public NativeOpinionReview Review;
        public IdeologyDefinition PreparedIdeology(int id) =>
            (uint)id < (uint)Campaign.Nations.Count ? Ideologies[id] : null;

        public void PrepareCountries()
        {
            Regime = Campaign.ElapsedDays > 365 ? GeopoliticalCycle.CurrentEraRegime(Campaign) : null;
            var count = Campaign.Nations.Count;
            Review = NativeOpinionReview.UseFor(Campaign.ElapsedDays, Waiting.Count, count) &&
                _snapshot.Begin(Campaign, Regime) ? _snapshot : null;
            if (Ideologies.Length < count) Ideologies = new IdeologyDefinition[count];
            else Array.Clear(Ideologies, 0, count);
            foreach (var relation in Waiting)
            {
                Prepare(relation.A);
                Prepare(relation.B);
            }

            void Prepare(int id)
            {
                if ((uint)id >= (uint)count) { Review = null; return; }
                if (Ideologies[id] is not null) return;
                if (Campaign.NationById(id) is not { } nation) { Review = null; return; }
                SocialMemory.NationKey(nation);
                var ideology = Ideologies[id] = PoliticsCore.IdeologyOf(nation);
                if (Review is not null && (nation.Id != id ||
                    !Review.Put(nation, ideology, Regime.HasValue && GreatPowers.Contains(id))))
                    Review = null;
            }
        }

        public SettleQueue(Campaign campaign)
        {
            Campaign = campaign;
            SettleRange = (from, to) =>
            {
                var week = Campaign.ElapsedDays >= 0 ? Campaign.ElapsedDays / 7 : 0;
                var scratch = _workerScratch ??= new WorkerBatchScratch();
                scratch.Pairs.Clear();
                var imagesOn = ImagesEnabled;
                var gps = GreatPowers;
                var lodSnap = LodSnapshot;
                var disputes = Disputes;
                var useDisputes = UseDisputes;

                for (var index = from; index < to; index++)
                {
                    var relation = Waiting[index];
                    var left = Campaign.NationById(relation.A);
                    var right = Campaign.NationById(relation.B);
                    if (left is not null && right is not null &&
                        !AiStatecraft.IsBackgroundSlotDueForWeek(week, relation.A, relation.B) &&
                        !AiStatecraft.IsActiveDiplomacyTier(Campaign, left, right, relation,
                            bordersKnown: false, borders: false, lodSnapshot: lodSnap))
                        continue;

                    if (left is null || right is null || left.IsHuman || right.IsHuman)
                    {
                        var explain = left?.IsHuman == true || right?.IsHuman == true;
                        Settle(Campaign, relation, explain);
                        continue;
                    }

                    scratch.Pairs.Add((relation, left, right));
                    if (scratch.Pairs.Count >= KernelChunkSize)
                        FlushSettleChunk(Campaign, scratch, imagesOn, gps, disputes, useDisputes, this);
                }

                if (scratch.Pairs.Count > 0)
                    FlushSettleChunk(Campaign, scratch, imagesOn, gps, disputes, useDisputes, this);
            };
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, SettleQueue> SettleQueues = new();

    /// <summary>
    /// The batch settle of the weekly pass, on the relations given, on this thread: the same chunked
    /// kernel the pass uses for two computer countries. For the tests that hold Explain to it.
    /// </summary>
    internal static void SettleInBatch(Campaign campaign, IReadOnlyList<DiplomaticRelation> relations)
    {
        if (campaign is null || relations is null) return;
        var scratch = _workerScratch ??= new WorkerBatchScratch();
        scratch.Pairs.Clear();
        var imagesOn = SocialMemory.ImagesEnabled(campaign);
        var greatPowers = AllianceSystem.GreatPowers(campaign);
        var disputes = campaign.Caches.TerritorialDisputes;
        disputes.WarmForTick(campaign);
        var useDisputes = disputes.IsActiveFor(campaign);
        for (var i = 0; i < relations.Count; i++)
        {
            var relation = relations[i];
            var left = campaign.NationById(relation.A);
            var right = campaign.NationById(relation.B);
            if (left is null || right is null) continue;
            scratch.Pairs.Add((relation, left, right));
            if (scratch.Pairs.Count >= KernelChunkSize) FlushSettleChunk(campaign, scratch, imagesOn, greatPowers, disputes, useDisputes);
        }
        if (scratch.Pairs.Count > 0) FlushSettleChunk(campaign, scratch, imagesOn, greatPowers, disputes, useDisputes);
        disputes.EndTick();
    }

#if DOF_KERNEL_TELEMETRY
    // Only SimBench uses this entry point. Exercise the live weekly path with
    // an independent queue, keeping any suspended campaign scan intact.
    internal static Action<DiplomaticRelation[]> ReviewProbe(Campaign campaign)
    {
        var queue = new SettleQueue(campaign);
        return rows =>
        {
            queue.Waiting.AddRange(rows);
            SettleWaiting(queue);
        };
    }
#endif

    /// <summary>
    /// Settle everything waiting, a relation a worker.
    ///
    /// A settle reads the two countries, their images of each other, the catalogue and the
    /// language tables, and writes one relation: its reasons, its opinion and the lines of its
    /// panel. No relation reads another, so the order they are settled in cannot be seen, and
    /// on the calling thread alone it is the order of the table as before. The one thing a
    /// settle could write outside its relation is a country's remembered social key, so those
    /// are asked for here first.
    /// </summary>
    private static void SettleWaiting(SettleQueue queue)
    {
        var waiting = queue.Waiting;
        if (waiting.Count == 0) return;
        var campaign = queue.Campaign;
        queue.ImagesEnabled = SocialMemory.ImagesEnabled(campaign);
        queue.GreatPowers = AllianceSystem.GreatPowers(campaign);
        queue.LodSnapshot = AiStatecraft.AcquireDiplomaticLod(campaign);
        var disputes = campaign.Caches.TerritorialDisputes;
        disputes.WarmForTick(campaign);
        queue.Disputes = disputes;
        queue.UseDisputes = disputes.IsActiveFor(campaign);
        queue.PrepareCountries();
        DeterministicParallel.ForRange(campaign, 0, waiting.Count, queue.SettleRange);
        disputes.EndTick();
        waiting.Clear();
    }

    /// <summary>The same weekly fade, yielded between batches of relationships.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(OpinionSystem))) yield break;
        // A seventh of them each day, every relation still once a week. All on one day made
        // that day's frame walk thirty thousand relations at once.
        //
        // The day's relations are gathered as the walk meets them and settled together on the
        // thread pool, not one by one: each costs over a microsecond of fetching scattered
        // memory - the relation, its reasons, two countries' images - which is work that waits,
        // and waiting is what several threads do well (opinion 165 -> 92 ms over the 14 late
        // days). Nothing else in this pass reads what a settle writes, so settling a relation a
        // little later than the walk met it cannot be seen. A relation with a mission is ticked
        // and settled where the walk meets it, as before: the mission's week writes that
        // relation, its sender's purse and a private line of the chronicle, none of which the
        // relations still waiting read.
        _ = AllianceSystem.GreatPowers(campaign);
        AiStatecraft.WarmDiplomaticLod(campaign);
        var queue = SettleQueues.GetValue(campaign, static c => new SettleQueue(c));
        queue.Waiting.Clear();
        var scanned = 0;
        var today = campaign.ElapsedDays;
        foreach (var relation in campaign.Relations.Values)
        {
            if (++scanned % 512 == 0) yield return 0;
            var expiredTruce = relation.Stance == DiplomaticStance.Truce && today >= relation.TruceUntil &&
                CampaignDiplomacy.RefreshExpiredTruce(campaign, relation);
            var due = (today + (relation.A + relation.B) % 7) % 7 == 0;
            if (relation.MissionByA is not null || relation.MissionByB is not null)
            {
                DiplomaticOutreach.Tick(campaign, relation);
                if (due || expiredTruce)
                {
                    var explain = campaign.NationById(relation.A)?.IsHuman == true ||
                                  campaign.NationById(relation.B)?.IsHuman == true;
                    Settle(campaign, relation, explain);
                }
                continue;
            }
            if (expiredTruce)
            {
                var explain = campaign.NationById(relation.A)?.IsHuman == true ||
                              campaign.NationById(relation.B)?.IsHuman == true;
                Settle(campaign, relation, explain);
                continue;
            }
            if (!due) continue;
            queue.Waiting.Add(relation);
            if (queue.Waiting.Count >= SettleBatch) SettleWaiting(queue);
        }
        SettleWaiting(queue);
    }
}
