// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // An open-ended term may affect different partners or territory even
    // while the paper itself stays byte-for-byte identical.
    private object DemandContext(UltimatumPaper paper, Nation sender, Nation target)
    {
        var government = paper.ChangeGovernment ? sender?.Government : null;
        var fleets = paper.FleetTransfer ? FleetTerms(target) : null;
        var ties = AffectedPartners(paper);
        var land = DemandLand(paper, sender, target);
        return (government, fleets, ties, land, DemandWar(paper));
    }

    private object FleetTerms(Nation target)
    {
        var hulls = _campaign.Fleets.Where(f => f.NationId == target.Id).Select(f => f.Id).Order();
        return (_campaign.Defines.UltimatumFleetShare, PaperTerms(hulls.ToArray()));
    }

    private object AffectedPartners(UltimatumPaper paper)
    {
        var allies = paper.BreakAlliances ? PaperTerms(_campaign.Relations.Values
            .Where(r => r.Stance == DiplomaticStance.Allied && (r.A == paper.ToId || r.B == paper.ToId))
            .Select(r => r.Other(paper.ToId)).Order().ToArray()) : null;
        var subjects = paper.ReleaseSubjects ? PaperTerms(_campaign.Nations
            .Where(n => n.AnswersTo(paper.ToId)).Select(n => n.Id).Order().ToArray()) : null;
        return (allies, subjects);
    }

    private object DemandLand(UltimatumPaper p, Nation sender, Nation target)
    {
        var claims = p.RenounceClaims ? _campaign.MapRevision : 0;
        var released = p.Liberate ? PaperTerms(Ultimatum.ReviewedGround(_campaign, new[] { p.LiberateRegion })) : null;
        var transfer = p.Annex || p.CedeOccupied ? AffectedProvinces(p, sender, target) : null;
        return (claims, released, transfer);
    }

    private string AffectedProvinces(UltimatumPaper paper, Nation sender, Nation target)
    {
        var map = _campaign.ProvinceMap;
        var controllers = _campaign.ProvinceController ?? map.ProvinceToNation;
        var land = Enumerable.Range(1, map.ProvinceCount);
        if (paper.Annex)
            return PaperTerms(land.Where(p => map.ProvinceToNation[p] == target.MapIndex).ToArray());
        var seized = land.Where(p => map.ProvinceToNation[p] == target.MapIndex && controllers[p] == sender.MapIndex);
        var lost = land.Where(p => map.ProvinceToNation[p] == sender.MapIndex && controllers[p] == target.MapIndex);
        return PaperTerms(new { Seized = seized.ToArray(), Lost = lost.ToArray() });
    }

    private StrategicWar DemandWar(UltimatumPaper paper)
    {
        if (!paper.WhitePeace && !paper.CedeOccupied) return null;
        return Warfare.OpenWars(_campaign).FirstOrDefault(w => !w.Ended &&
            w.Involves(paper.FromId) && w.Involves(paper.ToId));
    }
}
