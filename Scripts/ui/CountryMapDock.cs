using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Action<GlobePick> _countryMapPick;
    private Action _leaveCountryMap;
    private Func<bool> _cancelCountryPick;
    private enum CountryPage { Identity, Politics, Regions }
    private enum CountryTool { Country, Region, Capital, Recipient }

    private void PlaceCountryDock(PanelContainer panel, Control cover)
    {
        panel.Name = "CountryInspector";
        panel.MouseFilter = MouseFilterEnum.Stop;
        panel.SetAnchorsAndOffsetsPreset(LayoutPreset.RightWide);
        void Layout()
        {
            var width = Math.Clamp(cover.Size.X * .345f, 442f, 560f);
            var inset = cover.Size.Y < 800f ? 8f : 20f;
            panel.OffsetLeft = -width - inset;
            panel.OffsetRight = -inset;
            panel.OffsetTop = inset;
            panel.OffsetBottom = -inset;
        }
        cover.Resized += Layout;
        Layout();
    }

    private (Label Hint, Label Status) BeginCountryMap(Nation nation, bool focus)
    {
        var oldCountryOnly = _globe.CountrySelectionOnly;
        var hudVisible = _hudLayer is { Visible: true };
        if (hudVisible) _hudLayer.Visible = false;
        _globe.CountrySelectionOnly = true;
        _globe.LoadingInputBlocked = false;
        _globe.HighlightNation(nation?.MapIndex ?? -1);
        _leaveCountryMap = () =>
        {
            _globe.ClearPeacePreview();
            _globe.HighlightNation(hudVisible ? _selectedNation?.MapIndex ?? -1 : -1);
            _globe.CountrySelectionOnly = oldCountryOnly;
            if (hudVisible) _hudLayer.Visible = true;
        };
        if (focus) CenterCountry(nation);

        var caption = TexturedPanel(_authorCanvas, PanelSurface.Command);
        caption.Name = "CountryMapGuide";
        caption.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
        caption.Position = new Vector2(18, 18);
        caption.CustomMinimumSize = new Vector2(340, 0);
        var guide = PanelRows(caption, 15, 11, 6);
        var scenario = Title(_campaign.ScenarioId + "  ·  " + Tr("Country editor"), 13, Ui.Colour("text.accent"), true);
        scenario.Name = "CountryMapScenario";
        guide.AddChild(scenario);
        var hint = Title("", 15, Ui.Colour("text.body"));
        hint.Name = "CountryMapHint";
        guide.AddChild(hint);
        var status = Title("", 13, Ui.Colour("text.caption"));
        status.Name = "CountryMapStatus";
        status.Visible = false;
        guide.AddChild(status);
        return (hint, status);
    }

    private void CenterCountry(Nation nation)
    {
        if (nation is null || !CapitalCore.HasSeat(_campaign, nation)) return;
        _globe.FocusOn(CapitalCore.EffectiveLatitude(_campaign, nation), CapitalCore.EffectiveLongitude(_campaign, nation), 7.3f);
    }

    private void LeaveCountryMap()
    {
        _countryMapPick = null;
        _cancelCountryPick = null;
        _leaveCountryMap?.Invoke();
        _leaveCountryMap = null;
    }
}
