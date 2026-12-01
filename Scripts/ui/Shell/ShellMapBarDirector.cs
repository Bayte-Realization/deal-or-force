using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The director's camera on the map bar. While the world is watched its medallion stands in the
/// place of the turning Earth's, so the bar keeps its eight and their touch size; the turning Earth
/// stays a press away, in the panel of map modes beside the director's own chip (and on F6).
/// </summary>
internal sealed partial class ShellMapBarView
{
    private MedallionNodes _directorMedallion;
    private Button _directorChip;
    private (bool Observing, bool On, bool Alt, string Language)? _directorShown;

    private bool DirectorObserving => _ctx.IsObserverMode?.Invoke() ?? false;

    private void BuildDirectorMedallion()
    {
        _directorMedallion = CreateMedallion("ShellDirectorBtn", "icon_director_camera", "F",
            "director.short", "director.tip", () => { _ctx.ToggleDirectorCamera?.Invoke(); Refresh(); });
        _directorMedallion.Button.Visible = false;
        _medallionRow.AddChild(_directorMedallion.Button);
    }

    private void BuildDirectorChip(VBoxContainer parent)
    {
        _directorChip = CreateChipButton("", () => { _ctx.ToggleDirectorCamera?.Invoke(); Refresh(); });
        _directorChip.Name = "ShellDirectorMoreBtn";
        _directorChip.Visible = false;
        _directorChip.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        parent.AddChild(_directorChip);
    }

    private void LayoutDirector(float w, float h, bool compact, bool touch)
    {
        LayoutSingleMedallion(_directorMedallion, w, h, compact);
        if (_directorChip is not null) _directorChip.CustomMinimumSize = new Vector2(0, touch ? 44 : 30);
        _directorShown = null;
    }

    private void RefreshDirector(bool altVis)
    {
        if (_directorMedallion is null) return;
        var observing = DirectorObserving;
        var on = observing && (_ctx.IsDirectorCamera?.Invoke() ?? false);
        var shown = (observing, on, altVis, Loc.Language);
        if (_directorShown == shown) return;
        _directorShown = shown;
        _showcasePanMedallion.Button.Visible = !observing;
        _directorMedallion.Button.Visible = observing;
        StyleMedallion(_directorMedallion, on, altVis, "shell.state.positive");
        _directorMedallion.Button.TooltipText = Ui.Tip(
            $"{Loc.Get(on ? "director.stop" : "director.short")} (F)\n{Loc.Get(on ? "director.active_tip" : "director.tip")}", 52);
    }

    private void RefreshDirectorChip(StyleBox normal, StyleBox active, bool touch)
    {
        if (_directorChip is null) return;
        var observing = DirectorObserving;
        if (_directorChip.Visible != observing) _directorChip.Visible = observing;
        if (!observing) return;
        var on = _ctx.IsDirectorCamera?.Invoke() ?? false;
        var text = Loc.Get(on ? "director.more_on" : "director.more") + (touch ? "" : " (F)");
        if (_directorChip.Text != text) _directorChip.Text = text;
        _directorChip.TooltipText = Ui.Tip(Loc.Get(on ? "director.active_tip" : "director.tip"), 52);
        _directorChip.AddThemeStyleboxOverride("normal", on ? active : normal);
        _directorChip.AddThemeStyleboxOverride("hover", on ? active : _chipHoverBox);
        _directorChip.AddThemeColorOverride("font_color", Ui.Colour(on ? "shell.brass_hi" : "shell.paper"));
    }
}
