using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Opt-in layout for the three consequential diplomatic documents.
/// Reflow, don't scale the text back down. Scrollable bodies absorb longer content;
/// their action footers are siblings, so the last action never scrolls off the page.
/// Only a changed window/scale triggers a tree walk, not every simulation tick.
/// This node belongs to the dialog and owns no subscriptions on a surviving window.</summary>
public partial class DecisionDialogLayout : Node
{
    public Control Panel;
    public string LayoutKey;
    // Compact map tools reuse physical text/hit floors without becoming a modal.
    public bool PreservePlacement;
    public bool LeaveMapCentre;
    public float PlacementHeight = 180;
    public Control AvoidLeft, AvoidTop;
    private Vector2 _canvas, _pixelScale;
    private float _interfaceScale = -1;
    private double _nextCheck;
    private Vector2 _position, _size;
    private int _settleFrames;

    public override void _Ready() => Fit();

    // Dynamic comparison pages replace their rows while the window stays open.
    public void Refit() { _canvas = new Vector2(-1, -1); Fit(); }

    public override void _Process(double delta)
    {
        // Font changes invalidate minimum sizes lazily. A PanelContainer can retain
        // the tall size it calculated before wrapped paragraphs got their real width.
        // Let the containers sort, then reassert the bounded rectangle (no tree walk).
        if (_settleFrames > 0) { _settleFrames--; Panel.Position = _position; Panel.Size = _size; }
        _nextCheck -= delta;
        if (_nextCheck > 0) return;
        _nextCheck = .15;
        Fit();
    }

    private void Fit()
    {
        if (Panel?.GetParent() is not Control parent || !Panel.IsVisibleInTree()) return;
        var canvas = parent.Size;
        if (!float.IsFinite(canvas.X) || !float.IsFinite(canvas.Y) || canvas.X <= 0f || canvas.Y <= 0f) return;
        var scale = Ui.PixelScale(parent);
        var pixelScale = new Vector2(scale, scale);
        var preference = InterfaceScale.Applied;
        if (canvas == _canvas && pixelScale.IsEqualApprox(_pixelScale) && Math.Abs(preference - _interfaceScale) < .001f) return;
        _canvas = canvas; _pixelScale = pixelScale; _interfaceScale = preference;
        var authored = InterfaceSkin.Layout(LayoutKey ?? "modal.ultimatum");
        var left = canvas.X * authored.AnchorLeft + authored.OffsetLeft;
        var top = canvas.Y * authored.AnchorTop + authored.OffsetTop;
        var right = canvas.X * authored.AnchorRight + authored.OffsetRight;
        var bottom = canvas.Y * authored.AnchorBottom + authored.OffsetBottom;
        var fit = DecisionReadability.Fit(canvas.X, canvas.Y, scale, left, top, right - left, bottom - top,
            Ui.Metric("decision.minimum_width_pixels", 1100), Ui.Metric("decision.minimum_height_pixels", 760),
            Ui.Metric("decision.margin_pixels", 20));
        Panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
        var local = parent.GetGlobalTransformWithCanvas().AffineInverse();
        var toolLeft = AvoidLeft is null ? 120 : MathF.Max(120, (local * AvoidLeft.GetGlobalRect().End).X + 12);
        var toolTop = AvoidTop is null ? 148 : MathF.Max(148, (local * AvoidTop.GetGlobalRect().End).Y + 76);
        _position = new Vector2(fit.X, fit.Y);
        _size = new Vector2(fit.Width, fit.Height);
        if (PreservePlacement)
        {
            var width = MathF.Min(620, canvas.X - toolLeft - 20);
            if (LeaveMapCentre)
            {
                // Allow a finger on the target even when the sidebar is wide at 720p.
                var room = canvas.X * .5f - 32;
                width = MathF.Min(width, MathF.Max(300, room - toolLeft));
                toolLeft = MathF.Max(8, MathF.Min(toolLeft, room - width));
                toolTop = MathF.Max(10, MathF.Min(toolTop - 64, canvas.Y - 340));
            }
            // A tall list still needs its footer after the HUD and text are scaled.
            if (!LeaveMapCentre && PlacementHeight > 180)
                toolTop = Math.Clamp(canvas.Y - PlacementHeight - 20, 12, toolTop);
            _position = new Vector2(toolLeft, toolTop);
            _size = new Vector2(width, MathF.Min(PlacementHeight, MathF.Max(100, canvas.Y - toolTop - 20)));
        }
        Panel.Position = _position; Panel.Size = _size;
        foreach (var control in Panel.FindChildren("*", "Control", true, false).OfType<Control>())
        {
            if (control is not (Label or Button or LineEdit)) continue;
            if (control.HasMeta("readability_label_width_pixels"))
                control.CustomMinimumSize = new Vector2(MathF.Max(170, control.GetMeta("readability_label_width_pixels").AsSingle() / MathF.Max(.01f, scale)), control.CustomMinimumSize.Y);
            if (!control.HasMeta("decision_authored_font"))
            {
                // LabelSettings outranks a theme override. The old negotiation fit changed
                // the latter and left every explanatory paragraph at eight physical pixels.
                var original = control is Label { LabelSettings: not null } label
                    ? label.LabelSettings.FontSize : control.GetThemeFontSize("font_size");
                control.SetMeta("decision_authored_font", original);
                if (control is Label { LabelSettings: not null } owned)
                    owned.LabelSettings = (LabelSettings)owned.LabelSettings.Duplicate();
            }
            var font = DecisionReadability.FontSize(control.GetMeta("decision_authored_font").AsInt32(), scale, preference,
                Ui.Metric("decision.minimum_font_pixels", 14));
            if (control is Label { LabelSettings: not null } paragraph) paragraph.LabelSettings.FontSize = font;
            else control.AddThemeFontSizeOverride("font_size", font);
            if (control is OptionButton choice) choice.GetPopup().AddThemeFontSizeOverride("font_size", font);
            if (control is not (Button or LineEdit)) continue;
            if (!control.HasMeta("decision_authored_height")) control.SetMeta("decision_authored_height", control.CustomMinimumSize.Y);
            control.CustomMinimumSize = new Vector2(control.CustomMinimumSize.X,
                DecisionReadability.TargetHeight(control.GetMeta("decision_authored_height").AsSingle(), scale, preference,
                    Ui.Metric("decision.minimum_target_pixels", 32)));
        }
        _settleFrames = 3;
    }
}
