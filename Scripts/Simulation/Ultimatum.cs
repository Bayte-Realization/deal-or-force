using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// A demand for land that arrives before any war does.
///
/// The game already has every half of this: a peace conference can take a region from a
/// loser, and a declaration of war can be justified or not. What it did not have was the
/// step between them - the demand a country makes while everyone can still pretend this is
/// diplomacy. <see cref="Accept"/> is the deal: land changes hands without a shot, and the
/// target pays for it in stability rather than blood. <see cref="Refuse"/> is the force:
/// the refusal is remembered as a reason for war by the same machinery a reconquest uses.
///
/// Both answers teach the same lesson about the demander - the world watched a country
/// demand land at gunpoint, whichever way it went - so both go through
/// <see cref="Statecraft.RecordAnnexation"/> or the opinion system, never through nothing.
/// </summary>
public static partial class Ultimatum
{
    // Accepted means the operation was valid; Response distinguishes yield/refusal.
    public sealed record Outcome(bool Accepted, string Note);
    public enum Answer { Yield, Refuse }

    public static Answer Consider(Campaign c, Nation demander, Nation target, int region) =>
        Assess(c, demander, target, new Demand { Regions = new[] { region } }).Response;

    // Region eligibility for the picker; the complete package is validated again on send.
    public static bool CanDemand(Campaign c, Nation target, int region)
    {
        if (c?.ProvinceMap is null || target is null) return false;
        var map = c.ProvinceMap;
        var state = c.StateByMapIndex(region);
        if (state is null || state.NationMapIndex != target.MapIndex) return false;
        var controllers = c.ProvinceController ?? map.ProvinceToNation;
        var provinces = map.ProvincesOfState(region);
        var present = false;
        for (var i = 0; i < provinces.Length; i++)
        {
            var p = provinces[i];
            if (map.ProvinceToNation[p] != target.MapIndex || controllers[p] != target.MapIndex) return false;
            present = true;
        }
        if (!present) return false;
        var ownerStates = c.StatesOf(target);
        for (var si = 0; si < ownerStates.Length; si++)
        {
            var st = ownerStates[si];
            if (st.MapIndex == region) continue;
            var otherProvinces = map.ProvincesOfState(st.MapIndex);
            for (var pi = 0; pi < otherProvinces.Length; pi++)
                if (map.ProvinceToNation[otherProvinces[pi]] == target.MapIndex)
                    return true;
        }
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.ProvinceToState[p] != region && map.ProvinceToNation[p] == target.MapIndex)
                return true;
        }
        return false;
    }

    public static Outcome Accept(Campaign c, Nation demander, Nation target, int region) =>
        Resolve(c, demander, target, new Demand { Regions = new[] { region } }, Answer.Yield);
    public static Outcome Refuse(Campaign c, Nation demander, Nation target, int region) =>
        Resolve(c, demander, target, new Demand { Regions = new[] { region } }, Answer.Refuse);
}

/// <summary>A complete, atomically validated package through the replay/network queue.</summary>
public sealed class IssueUltimatumCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    // Compatibility with older recorded one-region commands.
    public int StateMapIndex { get; init; } = -1;
    public int[] StateMapIndices { get; init; } = Array.Empty<int>();
    public float Reparations { get; init; }
    public bool LiftEmbargo { get; init; }
    public bool NonAggression { get; init; }
    // The rest of the terms. Recorded commands from before these existed simply never set
    // them, which is what "not demanded" already means.
    public bool Annex { get; init; }
    public bool Vassalise { get; init; }
    public bool Disarm { get; init; }
    public bool BreakAlliances { get; init; }
    public bool ReleaseSubjects { get; init; }
    public bool TechnologyTransfer { get; init; }
    public bool ChangeGovernment { get; init; }
    public bool FleetTransfer { get; init; }
    public string SubjectKind { get; init; } = "";
    public bool TradeAgreement { get; init; }
    public bool EmbargoThird { get; init; }
    public int EmbargoOnId { get; init; }
    public bool BreakNamed { get; init; }
    public int BreakWithId { get; init; }
    public bool CancelGuarantee { get; init; }
    public int CancelGuaranteeId { get; init; }
    public bool JoinAlliance { get; init; }
    public bool AcceptGuarantee { get; init; }
    public bool MilitaryAccess { get; init; }
    public bool WhitePeace { get; init; }
    public bool CedeOccupied { get; init; }
    public bool Humiliate { get; init; }
    public bool ReleaseNamed { get; init; }
    public int ReleaseSubjectId { get; init; }
    public bool Liberate { get; init; }
    public int LiberateRegion { get; init; }
    public bool TransferNamed { get; init; }
    public int TransferSubjectId { get; init; }
    public bool RenounceClaims { get; init; }
    public Ultimatum.Outcome Result { get; private set; } = new(false, "No ultimatum was issued.");
    public Ultimatum.Answer? Response { get; private set; }

    public void Apply(Campaign campaign)
    {
        Result = new(false, "No ultimatum was issued.");
        Response = null;
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var demander = campaign.NationById(IssuerId);
        var target = campaign.NationById(TargetId);
        var regions = StateMapIndices ?? Array.Empty<int>();
        if (regions.Length == 0 && StateMapIndex >= 0) regions = new[] { StateMapIndex };
        var demand = new Ultimatum.Demand
        {
            Regions = regions, Reparations = Reparations, LiftEmbargo = LiftEmbargo, NonAggression = NonAggression,
            Annex = Annex, Vassalise = Vassalise, Disarm = Disarm, BreakAlliances = BreakAlliances,
            ReleaseSubjects = ReleaseSubjects, TechnologyTransfer = TechnologyTransfer,
            ChangeGovernment = ChangeGovernment, FleetTransfer = FleetTransfer, SubjectKind = SubjectKind ?? "",
            TradeAgreement = TradeAgreement, EmbargoThird = EmbargoThird, EmbargoOnId = EmbargoOnId,
            BreakNamed = BreakNamed, BreakWithId = BreakWithId, CancelGuarantee = CancelGuarantee,
            CancelGuaranteeId = CancelGuaranteeId, JoinAlliance = JoinAlliance, AcceptGuarantee = AcceptGuarantee,
            MilitaryAccess = MilitaryAccess, WhitePeace = WhitePeace, CedeOccupied = CedeOccupied,
            Humiliate = Humiliate, ReleaseNamed = ReleaseNamed, ReleaseSubjectId = ReleaseSubjectId,
            Liberate = Liberate, LiberateRegion = LiberateRegion,
            TransferNamed = TransferNamed, TransferSubjectId = TransferSubjectId, RenounceClaims = RenounceClaims
        };
        // Older commands without a region chose the largest eligible one.
        if (!Ultimatum.HasAnyTerm(demand) && target is not null)
        {
            var state = campaign.States.Where(s => Ultimatum.CanDemand(campaign, target, s.MapIndex))
                .OrderByDescending(s => s.Population).ThenBy(s => s.MapIndex).FirstOrDefault();
            if (state is not null) demand = demand with { Regions = new[] { state.MapIndex } };
        }
        var assessment = Ultimatum.Assess(campaign, demander, target, demand);
        if (!assessment.Valid) { Result = new(false, assessment.Reason); return; }
        Response = assessment.Response;
        Result = Ultimatum.Resolve(campaign, demander, target, demand, assessment.Response);
    }
}
