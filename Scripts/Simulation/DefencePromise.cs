// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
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

    internal static bool CharterMayApply(StrategicWar war) => war is { CivilConflict: false, Limited: false };

    internal static bool ActiveMembers(Campaign c, int responder, int caller) =>
        InternationalOrganizations.Eligible(c, c.NationById(responder)) &&
        InternationalOrganizations.Eligible(c, c.NationById(caller));

    internal static bool Covered(Campaign c, StrategicWar war, int responder, int caller) =>
        CharterMayApply(war) && InternationalOrganizations.HasDefencePartner(c, caller, responder) &&
        ActiveMembers(c, responder, caller);

    internal static DefencePromise Read(Campaign c, int responder, int caller, bool defending, bool allowCharters = true)
    {
        if (!defending) return default;
        var bond = CampaignDiplomacy.Peek(c, responder, caller);
        int charters = allowCharters ? ChartersFor(c, responder, caller).Count() : 0;
        return new(bond?.Stance == DiplomaticStance.Allied, bond?.GuaranteedBy(responder) == true, charters, true);
    }

    private static bool CoversBoth(InternationalOrganization org, int responder, int caller) =>
        InternationalOrganizations.ActivePact(org) && org.Members.Contains(caller) &&
        org.Members.Contains(responder) && InternationalOrganizations.Charter(org.CharterId)?.Defence == true;

    internal static IEnumerable<InternationalOrganization> ChartersFor(
        Campaign c, int responder, int caller)
    {
        if (!c.FeatureEnabled("organizations") || !ActiveMembers(c, responder, caller)) yield break;
        foreach (var org in c.Organizations)
            if (CoversBoth(org, responder, caller)) yield return org;
    }

    private static bool WeakenCharters(Campaign c, int responder, int caller)
    {
        bool pledged = false;
        foreach (var org in ChartersFor(c, responder, caller))
        {
            org.Cohesion = Math.Max(0, org.Cohesion - CohesionCost);
            pledged = true;
        }
        return pledged;
    }

    internal static void Break(Campaign c, Nation friend, int caller, DiplomaticRelation bond, bool allowCharters = true)
    {
        bool pledged = allowCharters && WeakenCharters(c, friend.Id, caller);
        if (bond.Stance == DiplomaticStance.Allied)
        {
            AllianceSystem.EndAgreement(c, friend, c.NationById(caller), bond);
            pledged = true;
        }
        if (bond.GuaranteedBy(friend.Id))
        {
            if (friend.Id == bond.A) bond.GuaranteeByA = false;
            else bond.GuaranteeByB = false;
            c.NoteAllianceChange();
            OpinionSystem.Forget(c, bond, "guaranteed_us");
            pledged = true;
        }
        if (!pledged) return;
        bond.LastActionDay = c.ElapsedDays;
        OpinionSystem.Remember(c, bond, "abandoned_us");
        friend.Stability = Math.Clamp(friend.Stability - c.Defines.BrokenPromiseStabilityCost, 0f, 1f);
        PrestigeSystem.Adjust(friend, -PrestigeCost);
        c.MarkStrategicChange();
    }
}

public static partial class CampaignFingerprint
{
    // Do not accept a button pressed for a different coalition or promise.
    internal static ulong ForCall(Campaign c, WarInterventionRequest request)
    {
        var war = Warfare.WarById(c, request.WarId);
        if (war is not { Ended: false } || !war.Involves(request.RequesterId)) return 0;
        ulong hash = 14695981039346656037UL;
        MixCall(request, ref hash);
        MixDefencePromise(c, request, war, ref hash);
        Mix(ref hash, BitConverter.SingleToInt32Bits(c.Defines.BrokenPromiseStabilityCost));
        foreach (var id in war.EnemiesOf(request.RequesterId).Order()) Mix(ref hash, id);
        return hash;
    }

    private static void MixDefencePromise(Campaign c, WarInterventionRequest request, StrategicWar war, ref ulong hash)
    {
        var promise = DefencePromise.Read(c, request.DonorId, request.RequesterId,
            war.IsDefending(request.RequesterId), DefencePromise.CharterMayApply(war));
        Mix(ref hash, promise.Defending ? 1 : 0);
        Mix(ref hash, promise.Alliance ? 1 : 0);
        Mix(ref hash, promise.Guarantee ? 1 : 0);
        Mix(ref hash, promise.Charters);
        if (promise.Charters == 0) return;
        var charters = DefencePromise.ChartersFor(c, request.DonorId, request.RequesterId);
        if (promise.Charters > 1) charters = charters.OrderBy(o => o.Id);
        foreach (var charter in charters) Mix(ref hash, charter.Id);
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
