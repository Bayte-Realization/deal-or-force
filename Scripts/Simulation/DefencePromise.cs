// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;

namespace DealOrForce.Simulation;

// One reckoning for the forecast, the player's explicit refusal and an AI
// government's refusal of its defensive obligations. An offensive invitation
// creates no defensive obligation.
internal readonly record struct DefencePromise(bool Alliance, bool Guarantee, int Charters, bool Defending)
{
    internal const float CohesionCost = .08f;
    internal const float PrestigeCost = 12f;
    internal bool Binding => Alliance || Guarantee || Charters > 0;

    internal static DefencePromise Read(Campaign c, int responder, int caller, bool defending)
    {
        if (!defending) return default;
        var bond = CampaignDiplomacy.Peek(c, responder, caller);
        var charters = 0;
        foreach (var org in InternationalOrganizations.Memberships(c, caller))
            if (Mutual(org, responder)) charters++;
        return new(bond?.Stance == DiplomaticStance.Allied, bond?.GuaranteedBy(responder) == true, charters, true);
    }

    private static bool Mutual(InternationalOrganization org, int responder) =>
        org.Members.Contains(responder) && InternationalOrganizations.Charter(org.CharterId)?.Defence == true;

    internal static void Break(Campaign c, Nation friend, int caller, DiplomaticRelation bond)
    {
        foreach (var org in InternationalOrganizations.Memberships(c, caller))
            if (Mutual(org, friend.Id)) org.Cohesion = Math.Max(0, org.Cohesion - CohesionCost);
        if (bond.Stance == DiplomaticStance.Allied)
        {
            bond.Stance = DiplomaticStance.Neutral;
            c.NoteAllianceChange();
            OpinionSystem.Forget(c, bond, "alliance");
        }
        if (bond.GuaranteedBy(friend.Id))
        {
            if (friend.Id == bond.A) bond.GuaranteeByA = false;
            else bond.GuaranteeByB = false;
            c.NoteAllianceChange();
            OpinionSystem.Forget(c, bond, "guaranteed_us");
        }
        OpinionSystem.Remember(c, bond, "abandoned_us");
        friend.Stability = Math.Clamp(friend.Stability - c.Defines.BrokenPromiseStabilityCost, 0f, 1f);
        PrestigeSystem.Adjust(friend, -PrestigeCost);
    }
}

public static partial class CampaignFingerprint
{
    // Do not accept a button pressed for a different coalition or promise.
    internal static ulong ForCall(Campaign c, WarInterventionRequest request)
    {
        var war = Warfare.WarById(c, request.WarId);
        if (war is null || war.Ended || !war.Involves(request.RequesterId)) return 0;
        ulong hash = 14695981039346656037UL;
        MixCall(request, ref hash);
        var promise = DefencePromise.Read(c, request.DonorId, request.RequesterId, war.IsDefending(request.RequesterId));
        Mix(ref hash, promise.Defending ? 1 : 0);
        Mix(ref hash, promise.Alliance ? 1 : 0);
        Mix(ref hash, promise.Guarantee ? 1 : 0);
        Mix(ref hash, promise.Charters);
        Mix(ref hash, BitConverter.SingleToInt32Bits(c.Defines.BrokenPromiseStabilityCost));
        foreach (var id in war.EnemiesOf(request.RequesterId).OrderBy(id => id)) Mix(ref hash, id);
        return hash;
    }

    private static void MixCall(WarInterventionRequest r, ref ulong hash)
    {
        Mix(ref hash, r.Id); Mix(ref hash, r.RequesterId); Mix(ref hash, r.DonorId);
        Mix(ref hash, r.WarId); Mix(ref hash, r.CreatedDay); Mix(ref hash, r.ExpiresDay);
        Mix(ref hash, (int)r.State); Mix(ref hash, r.ClosedDay); Mix(ref hash, r.HumanConsent ? 1 : 0);
    }

    private static void MixWarCalls(Campaign c, ref ulong hash)
    {
        Mix(ref hash, c.NextInterventionRequestId);
        Mix(ref hash, c.InterventionRequests.Count);
        foreach (var request in c.InterventionRequests) MixCall(request, ref hash);
        Mix(ref hash, c.InterventionCooldowns.Count);
        foreach (var cd in c.InterventionCooldowns)
        {
            Mix(ref hash, cd.RequesterId); Mix(ref hash, cd.DonorId); Mix(ref hash, cd.ReadyOnDay);
        }
    }
}
