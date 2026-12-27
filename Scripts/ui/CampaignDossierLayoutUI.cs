using System;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private bool _campaignDossierLayoutWired;
    private int _campaignDossierLayoutRevision;

    // Keep the map centre free for inspection. The decision browser has two columns
    // and may use that extra space while it is active.
    private bool TouchDossierOpen() => ArmyTouch && _sidePanel is { Visible: true } &&
        _battleDetailControls is not { Visible: true } && _planningBar is not { Visible: true };

    private static float DossierWidth(float viewport, float left, float right, bool agenda)
    {
        var target = agenda ? Math.Clamp(viewport * .57f, 718, 904) : Math.Clamp(viewport * .39f, 450, 628);
        var limit = agenda ? right : Math.Min(right, viewport * .5f - 10);
        return Math.Min(target, Math.Max(280, limit - left));
    }

    private ShellRect FitPhoneDossier(ShellLayoutProfile profile, ShellRect box)
    {
        if (!profile.TouchMode || !TouchDossierOpen()) return box;
        var right = profile.AlertColumn.W > 0 ? profile.AlertColumn.X - 10 : profile.ViewportWidth - 10;
        var width = DossierWidth(profile.ViewportWidth, box.X, right, _decisionControls is { Visible: true });
        var top = box.Y;
        if (box.X + width > profile.TouchModeBar.X && profile.TouchModeBar.W > 0)
            top = Math.Max(top, profile.TouchModeBar.Bottom + 6);
        var bottom = Math.Min(profile.Strip.Y, profile.MapBar.Y) - 6;
        return box with { W = width, Y = top, H = Math.Max(200, bottom - top) };
    }

    private void FitClassicPhoneDossier(Control panel, float headerBottom, float gap)
    {
        var x = panel.Position.X;
        var right = _hudLayer.Size.X - gap;
        if (_outliner is { Visible: true } && _outliner.Position.X > x + 280)
            right = Math.Min(right, _outliner.Position.X - gap);
        var width = DossierWidth(_hudLayer.Size.X, x, right, panel == _sidePanel && _decisionControls is { Visible: true });
        var bottom = _hudLayer.Size.Y - gap;
        if (_armyBar is { Visible: true } && _armyBar.Position.Y > headerBottom + 200)
            bottom = Math.Min(bottom, _armyBar.Position.Y - gap);
        if (_mapControlsPanel is { Visible: true } && _mapControlsPanel.Position.X < x + width &&
            _mapControlsPanel.Position.Y > headerBottom + 200)
            bottom = Math.Min(bottom, _mapControlsPanel.Position.Y - gap);
        if (bottom < headerBottom + 200) return;
        panel.Position = new Vector2(x, headerBottom);
        panel.Size = new Vector2(width, bottom - headerBottom);
    }

    private void LayoutCampaignDossier()
    {
        if (_sidePanel is null || _hudLayer is null || _hudNavigationPanel is null) return;
        if (!_campaignDossierLayoutWired)
        {
            _campaignDossierLayoutWired = true;
            _sidePanel.VisibilityChanged += () =>
            {
                var revision = ++_campaignDossierLayoutRevision;
                if (_sidePanel.Visible) SettleCampaignDossierLayout(revision);
            };
        }

        // The rail can grow to fit its controls while canvas stretching still scales the
        // authored dossier rectangle. Reapply that rectangle before reserving the actual
        // rail/header footprint, so a resize or language change never accumulates an inset.
        if (IsNewShellActive && _newShellBuilt && TouchDossierOpen())
        {
            SyncNewShellLeftAndBottomDock();
            return;
        }
        Ui.Place(_sidePanel, "hud.side_panel");
        if (_sidePanel.AnchorTop == 0) _sidePanel.OffsetTop += _hudHeaderExtra;
        if (_sidePanel.AnchorBottom == 0) _sidePanel.OffsetBottom += _hudHeaderExtra;

        var local = _hudLayer.GetGlobalTransformWithCanvas().AffineInverse();
        var railEnd = local * (_hudNavigationPanel.GetGlobalTransformWithCanvas() * _hudNavigationPanel.Size);
        var gap = Mathf.Clamp(Ui.Metric("hud.dock_gap", 8), 4, 24);
        var shift = Mathf.Max(0, railEnd.X + gap - _sidePanel.Position.X);
        // Move both edges atomically. Raising OffsetLeft first temporarily shrinks
        // a panel at its content minimum; Godot grows OffsetRight to compensate,
        // and then adding shift to that edge widens the panel a second time.
        _sidePanel.Position += new Vector2(shift, 0);
        if (_battleDetailControls is { Visible: true })
        {
            var scale = BattlePixelScale();
            var wanted = Mathf.Max(_sidePanel.Size.X,
                Ui.Metric("combat.dossier_minimum_width_pixels", 640) / scale);
            _sidePanel.OffsetRight = Mathf.Min(_hudLayer.Size.X - gap, _sidePanel.OffsetLeft + wanted);
        }
        if (_hudTopPanel is not null)
        {
            var headerEnd = local * (_hudTopPanel.GetGlobalTransformWithCanvas() * _hudTopPanel.Size);
            _sidePanel.OffsetTop += Mathf.Max(0, headerEnd.Y + gap - _sidePanel.Position.Y);
            if (_battleDetailControls is { Visible: true } && !IsNewShellActive && ArmyTouch)
                FitClassicBattleDock(headerEnd.Y + gap, gap);
            else if (!IsNewShellActive && TouchDossierOpen())
                FitClassicPhoneDossier(_sidePanel, headerEnd.Y + gap, gap);
        }
    }

    private async void SettleCampaignDossierLayout(int revision)
    {
        // Nation content is filled after showing the panel. Its first intrinsic
        // minimum/flow sort can grow the PanelContainer after the last HUD layout,
        // even while the rail and the window have not changed. Settle that opening
        // too; previously only a later HUD resize or explicit layout corrected it.
        for (var frame = 0; frame < 4; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!GodotObject.IsInstanceValid(this) || revision != _campaignDossierLayoutRevision ||
                !_sidePanel.Visible) return;
            LayoutCampaignDossier();
        }
    }
}
