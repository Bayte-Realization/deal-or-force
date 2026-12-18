using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // One active placement tool at a time. Never retain a Campaign or its orders here.
    private PlacementQueueMark[] _placementMarks = Array.Empty<PlacementQueueMark>();
    private (long Hour, int Owner, int Version, int Count, int MapRevision, bool Recruitment)? _placementStamp;
    private Label _placementLegend;

    private void AttachPlacementLegend(VBoxContainer rows)
    {
        // Both placement modes enter here, even with no queued orders or while the world is busy.
        _shell?.Alerts.SetPlacementActive(true);
        _placementLegend = WrappedUltimatumText("", 13);
        _placementLegend.Name = "PlacementQueueLegend";
        _placementLegend.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
        rows.AddChild(_placementLegend);
    }

    private void ClearPlacementMarks()
    {
        _shell?.Alerts.SetPlacementActive(false);
        _placementStamp = null;
        _placementLegend = null;
        _placementMarks = Array.Empty<PlacementQueueMark>();
        if (IsInstanceValid(_globe)) _globe.ClearPlacementQueueMarks();
    }

    // Called on entry and after an order. Polling is confined to the existing placement timer.
    // The timer keeps remote acceptances and day changes visible even over the placement panel.
    private void SyncPlacementMarks(bool recruitment, bool force = false)
    {
        var world = _campaign;
        var panel = recruitment ? _recruitmentPlacement : _constructionPlacement;
        if (!IsInstanceValid(_globe) || !IsInstanceValid(panel)) return;
        if (world is null || _observerMode || !panel.IsVisibleInTree())
        {
            if (_placementStamp.HasValue)
            {
                _globe.ClearPlacementQueueMarks();
                _placementStamp = null;
                _placementMarks = Array.Empty<PlacementQueueMark>();
                if (IsInstanceValid(_placementLegend)) _placementLegend.Hide();
            }
            return;
        }
        if (!world.TryEnterRead(0, requestWindowOnMiss: false)) return;
        try
        {
            if (world.MidStep) return;
            if (world.ObserverMode || world.Player is not { IsHuman: true, IsPlayer: true } owner ||
                (recruitment && owner.Id != _placingRecruitmentIssuer) ||
                (_placementStamp is { } past && owner.Id != past.Owner))
            {
                if (recruitment) CancelRecruitmentPlacement();
                else CancelConstructionPlacement();
                return;
            }
            var stamp = ((long)world.ElapsedHours, owner.Id,
                recruitment ? world.NextRecruitmentId : world.Construction.Revision,
                recruitment ? world.Recruitment.Count : world.Construction.Count, world.MapRevision, recruitment);
            if (!force && _placementStamp == stamp) return;
            _placementMarks = PlacementQueueMark.Snapshot(world, recruitment);
            _placementStamp = stamp;
        }
        finally { world.ExitRead(); }
        _globe.SetPlacementQueueMarks(_placementMarks, recruitment, panel, _shell?.Alerts.PlacementObstacle);
        if (!IsInstanceValid(_placementLegend)) return;
        var active = 0;
        var waiting = 0;
        foreach (var mark in _placementMarks)
        {
            active += mark.Active;
            waiting += mark.Waiting;
        }
        _placementLegend.Text = Loc.Format(recruitment ? "placement.queue.recruit" : "placement.queue.build", active, waiting)
            + "\n" + Loc.Get("placement.queue.key");
        _placementLegend.Visible = _placementMarks.Length != 0;
        _constructionPreviewHour = -1;
    }

    private string PlacementAtRegion(int index, bool recruitment)
    {
        foreach (var mark in _placementMarks)
        {
            if (mark.StateMapIndex != index) continue;
            var rows = new List<string>(mark.Types.Count);
            foreach (var item in mark.Types)
            {
                var name = item.TypeId;
                if (recruitment)
                {
                    if (UnitTypeCatalog.Get(item.TypeId) is { } unit) name = RecruitmentName(unit);
                }
                else if (BuildingCatalog.TryParse(item.TypeId, out var kind))
                    name = Tr(BuildingEraPresentation.Definition(_campaign, kind).Name);
                rows.Add(Loc.Format("placement.queue.item", name, item.Total));
            }
            return "\n" + Loc.Format("placement.queue.here", mark.Active, mark.Waiting)
                + "\n" + string.Join(" · ", rows);
        }
        return "";
    }
}
