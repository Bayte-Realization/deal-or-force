using System;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

// Keep the same eight destinations and a persistent war cell. Small touch screens
// have room for four readable figures and a named switch in the same footprint.
internal sealed partial class ShellCornerView
{
    private Button _metricPage;
    private PanelContainer _outputNote;
    private Label _outputText;
    private bool _showEconomy;

    private void BuildMetricPages(HBoxContainer parent)
    {
        _metricPage = new Button
        {
            Name = "ShellMetricPage", Visible = false, ClipText = true,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand, FocusMode = Control.FocusModeEnum.None
        };
        _metricPage.AddThemeStyleboxOverride("normal",
            Ui.ChromeBox("shell.plate_top", .85f, "shell.brass_hi", .8f, cornerRadius: 2, borderWidth: 1));
        _metricPage.AddThemeStyleboxOverride("hover", _cellHoverStyle);
        _metricPage.AddThemeStyleboxOverride("pressed", _ctx.PressedWellStyle());
        _metricPage.AddThemeFontOverride("font", _ctx.Font("shell.serif_semibold"));
        _metricPage.AddThemeFontSizeOverride("font_size", Ui.ChromeText(12));
        _metricPage.AddThemeColorOverride("font_color", Ui.Colour("shell.brass_hi"));
        _metricPage.Pressed += () =>
        {
            _showEconomy = !_showEconomy;
            _ctx.PlayCue?.Invoke("ui_select");
            Layout(_profile, _atWar);
        };
        parent.AddChild(_metricPage);

        _outputNote = new PanelContainer
        {
            Name = "ShellOutputNote", Visible = false, ClipContents = true,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _outputNote.AddThemeStyleboxOverride("panel",
            Ui.ChromeBox("shell.plate_top", .96f, "shell.brass_dim", .8f, cornerRadius: 2, borderWidth: 1, padX: 8, padY: 2));
        _ctx.NavigationRoot.AddChild(_outputNote);
        _outputText = new Label
        {
            Name = "ShellOutputText", MouseFilter = Control.MouseFilterEnum.Ignore, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.Off, ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        _outputText.AddThemeFontSizeOverride("font_size", Ui.ChromeText(13));
        _outputText.AddThemeColorOverride("font_color", Ui.Colour("shell.paper"));
        _outputText.AddThemeFontOverride("font", _ctx.Font("shell.serif"));
        _outputNote.AddChild(_outputText);
    }

    private float LayoutMetricPages(ShellLayoutProfile profile, bool atWar, float x)
    {
        var paged = profile.TouchMode && profile.StatCellWidth < 112f;
        _metricPage.Visible = paged;
        var note = paged && _showEconomy && !(_ctx.IsObserverMode?.Invoke() ?? false);
        _outputNote.Visible = note;
        _xpStrip.ShowEconomyInstead(note);
        if (!paged) return profile.StatCellWidth;
        var width = (atWar ? 9 : 8) * profile.StatCellWidth;
        var pageWidth = Math.Clamp(MathF.Floor(width * .16f), 66f, 90f);
        var cellWidth = MathF.Floor((width - pageWidth) / (atWar ? 5 : 4));
        _metricPage.CustomMinimumSize = new Vector2(width - cellWidth * (atWar ? 5 : 4), profile.StatCellHeight);
        _metricPage.Text = Loc.Get(_showEconomy ? "hud.metrics.overview" : "hud.metrics.economy");
        if (note)
        {
            _outputText.Text = Loc.Get("hud.economy.short");
            var strip = ShellLayout.XpStripRect(profile);
            ShellContext.PlaceRect(_outputNote, new ShellRect(x - 2f, strip.Y, width + 4f, Math.Max(36f, strip.H)));
        }
        return cellWidth;
    }

    private bool ShowMetric(string id) =>
        !_metricPage.Visible || _showEconomy == (id is "GDP" or "Population" or "Debt" or "Inflation");
}
