using System;

namespace DealOrForce.Simulation;

public sealed partial class Campaign
{
    // Applied only while creating a scenario. A normal save load must never clear
    // a pact or a war that the players created afterwards, even on the first day.
    private bool _restoreOwnersAtOpening;
    internal OpeningPartners OpeningActors;

    internal void ResetOpeningDiplomacy()
    {
        OpeningActors = null;
        Wars.Clear();
        Battles.Clear();
        FrontLines.Clear();
        Sponsorships.Clear();
        Coalitions.Clear();
        foreach (var army in Armies)
        {
            army.BattleId = -1;
            army.FrontLineId = -1;
        }
        MarkWarsChanged();
        ResetOpeningAgreements();
        ResetOpeningClaimsOnGround();
        NoteAllianceChange();
        WarCoalition.InvalidateRoutes(this);
        Warfare.InvalidateAccessRoutes(this);
        MarkStrategicChange();
    }

    private void ResetOpeningAgreements()
    {
        foreach (var nation in Nations)
        {
            if (nation.IsSubject) SubjectSystem.Release(this, nation);
            nation.TributePaidWeekly = 0;
            nation.TributeTakenWeekly = 0;
        }
        // Release can leave diplomatic memories. Empty both tables and their slot
        // ledgers together, before adding any of the author's explicit exceptions.
        ActiveOrder.Compact(Relations, new());
        DormantOrder.Compact(DormantRelations, new());
        RelationTableRevision++;
        RelationMoveRevision++;
        Organizations.Clear();
        LandArrangements.Clear();
        LeaseOffers.Clear();
        DealOffers.Clear();
        UltimatumPapers.Clear();
        AssistanceRequests.Clear();
        AssistanceCooldowns.Clear();
        ArmsShipmentRequests.Clear();
        ArmsShipmentCooldowns.Clear();
        InterventionRequests.Clear();
        InterventionCooldowns.Clear();
        TradeRoutes.Clear();
        TradeRoutesDay = -1;
    }

    private void ResetOpeningClaimsOnGround()
    {
        foreach (var state in States) state.StartController = "";
        if (ProvinceMap is null)
        {
            _restoreOwnersAtOpening = true;
            return;
        }
        RestoreOpeningOwners(ProvinceMap.ProvinceToNation);
    }

    private void RestoreOpeningOwners(ushort[] owners)
    {
        Array.Copy(owners, ProvinceController, owners.Length);
        Array.Clear(ProvinceOccupation);
        _restoreOwnersAtOpening = false;
    }
}
