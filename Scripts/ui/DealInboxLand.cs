// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // A region number can be recycled when two parts reunite. The provinces are
    // the receipt. Their present-day regions supply labels only, never the crop.
    private readonly record struct OfferLand(Ultimatum.Side Display, int[] Provinces, bool Missing)
    {
        internal bool CanLocate => !Display.ReleaseRegions && Provinces.Length > 0;
    }

    private OfferLand ReadOfferLand(Ultimatum.Side side, int[] saved, bool verified)
    {
        if (side.Regions is not { Length: > 0 }) return new(side, Array.Empty<int>(), false);
        saved ??= Array.Empty<int>();
        if (verified) return new(side, saved, false);
        var ids = saved.Where(p => OfferProvinceOnMap(_campaign, p)).Distinct().ToArray();
        var display = DealNegotiations.Copy(side);
        display.Regions = ids.Length == 0 ? Array.Empty<int>() : DealPlaceLinks.CurrentRegions(_campaign, ids);
        return new(display, ids, ids.Length == 0 || ids.Length != saved.Length);
    }

    private static bool OfferProvinceOnMap(Campaign c, int p)
    {
        var map = c.ProvinceMap;
        if (!DealPlaceLinks.IsLand(map, p)) return false;
        if (c.StateByMapIndex(map.ProvinceToState[p]) is null) return false;
        var cell = map.ProvinceCenterCell[p];
        return (uint)cell < map.CellToProvince.Length && map.CellToProvince[cell] == p;
    }

    private void AddOfferTerms(DealOffer paper, Nation player, (Nation From, Nation To) parties, bool verified)
    {
        // Only a live offer which passed the exact-ground check may use its original
        // region numbers. No projection ever goes into a command or a review.
        var from = ReadOfferLand(paper.From, paper.FromProvinces, verified);
        var to = ReadOfferLand(paper.To, paper.ToProvinces, verified);
        var view = paper.Terms with { From = from.Display, To = to.Display };
        var summary = Ultimatum.DealSummary(_campaign, parties.From, parties.To, view);
        if (from.Missing || to.Missing) summary = WithMissingLand(summary);
        var terms = WrappedUltimatumText(summary, 16);
        terms.Name = "DiplomaticOfferTerms";
        _dealInboxDetail.AddChild(terms);
        if (paper.State == DealOfferState.Accepted)
            AddSignedLandLinks(paper, (from, to), OfferMapAction(paper, player, terms));
        var (ours, theirs) = paper.FromId == player.Id ? (from, to) : (to, from);
        AddOfferPreview(ours, theirs, paper.Pending);
    }

    private string WithMissingLand(string summary) =>
        (summary.Length == 0 ? "" : summary + "\n") + Tr("dispatch.inbox.land_missing");

    private void AddSignedLandLinks(DealOffer paper, (OfferLand From, OfferLand To) sides, Action<int> focus)
    {
        if (sides.From.CanLocate)
            DealPlaceLinks.Add(_dealInboxDetail, _campaign, new(paper.FromId, paper.ToId, sides.From.Provinces), focus);
        if (sides.To.CanLocate)
            DealPlaceLinks.Add(_dealInboxDetail, _campaign, new(paper.ToId, paper.FromId, sides.To.Provinces), focus);
    }

    private void AddOfferPreview(OfferLand ours, OfferLand theirs, bool pending)
    {
        var preview = new DealTerritoryPreview();
        _dealInboxDetail.AddChild(preview);
        preview.RefreshProvinces(_campaign, ours.Provinces, theirs.Provinces,
            (ours.Display.ReleaseRegions, theirs.Display.ReleaseRegions));
        if (!preview.Visible) return;
        if (!pending) _dealInboxDetail.AddChild(WrappedUltimatumText("dispatch.inbox.land_today", 13));
        _dealInboxDetail.AddChild(WrappedUltimatumText("Gold: you give. Green: you receive. Hatched: becomes independent.", 12));
    }

    private Action<int> OfferMapAction(DealOffer paper, Nation viewer, Control terms)
    {
        var world = _campaign;
        bool VisibleTerms() => IsInstanceValid(terms) && terms.IsVisibleInTree();
        void Open(int province)
        {
            if (!VisibleTerms() || !ReadingOffer(world, viewer, paper)) return;
            if (!OfferedProvince(paper, province) || !OfferProvinceOnMap(world, province)) return;
            CloseDealComposer();
            FocusDealProvinceOnMap(province);
        }
        // An old callback must not supersede a newer navigation, even before
        // the campaign read gate lets us check the live seat and receipt.
        return province =>
        {
            if (VisibleTerms()) RedrawSameLetter(() => Open(province));
        };
    }

    private bool ReadingOffer(Campaign world, Nation viewer, DealOffer paper)
    {
        if (!CurrentOfferViewer(world, viewer)) return false;
        return _dealInboxSelected == paper.Id && SignedBy(viewer, paper) &&
            world.DealOffers.Contains(paper) && HasReadableParties(paper);
    }

    private bool CurrentOfferViewer(Campaign world, Nation viewer) =>
        ReferenceEquals(world, _campaign) && ReferenceEquals(world.Player, viewer) &&
        !_observerMode && !world.ObserverMode;

    private static bool SignedBy(Nation viewer, DealOffer paper) =>
        paper.State == DealOfferState.Accepted && (paper.FromId == viewer.Id || paper.ToId == viewer.Id);

    private static bool OfferedProvince(DealOffer paper, int p) =>
        !paper.From.ReleaseRegions && paper.FromProvinces?.Contains(p) == true ||
        !paper.To.ReleaseRegions && paper.ToProvinces?.Contains(p) == true;
}
