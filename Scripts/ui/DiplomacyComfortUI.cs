using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private float _diplomacyComfortPixels = -1, _diplomacyComfortPreference = -1;

    private void StyleDiplomacyCountrySelection(DiplomacyRow row)
    {
        var selected = row.Nation?.Id == _diplomacySelectedId;
        // Selection is a frame, not a tint over the country's actual flag.
        row.Select.Modulate = Colors.White;
        row.Select.AddThemeStyleboxOverride("normal", AtlasSurfaceSkin.NavTile(selected, 0));
        row.Select.AddThemeStyleboxOverride("hover", AtlasSurfaceSkin.NavTile(selected, 1));
        row.Select.AddThemeStyleboxOverride("pressed", AtlasSurfaceSkin.NavTile(selected, 2));
    }

    private void FitDiplomacyComfort(bool full = true)
    {
        if (_diplomacyLayer is not { Visible: true } || _diplomacyCountryColumn is null) return;
        if (_diplomacyFitBatchDepth > 0)
        {
            _diplomacyFitDirty = true;
            if (full) _diplomacyFitDirtyFull = true;
            return;
        }
        ApplyDiplomacyMobilePaneLayout();
        var scale = Ui.PixelScale(_diplomacyLayer);
        var preference = InterfaceScale.Applied;
        var changed = MathF.Abs(scale - _diplomacyComfortPixels) > .001f ||
                      MathF.Abs(preference - _diplomacyComfortPreference) > .001f;
        _diplomacyComfortPixels = scale; _diplomacyComfortPreference = preference;
        // Shares of the room the window was given, not of the width it has: the body's width grows with
        // these minimums, so shares of it ratcheted up to the caps (490 and 450) and pushed the window
        // past a phone's screen, its close button off the edge (fit pass, 5 December 2026).
        var body = _diplomacyCountryColumn.GetParent() as Control;
        var panel = _diplomacyLayer.GetNodeOrNull<Control>("DiplomacyWorkspacePanel");
        var available = panel is not null ? WindowFit.RoomWidth(panel) - 40f : body?.Size.X ?? 0;
        if (available > 0)
        {
            if (InterfaceScale.CompactCanvas)
            {
                if (_diplomacyCountryColumn.CustomMinimumSize.X != 0f)
                    _diplomacyCountryColumn.CustomMinimumSize = new Vector2(0, _diplomacyCountryColumn.CustomMinimumSize.Y);
                if (_diplomacyActionColumn.CustomMinimumSize.X != 0f)
                    _diplomacyActionColumn.CustomMinimumSize = new Vector2(0, _diplomacyActionColumn.CustomMinimumSize.Y);
            }
            else
            {
                _diplomacyCountryColumn.CustomMinimumSize = new Vector2(Math.Clamp(available * .30f, 360, 490), 0);
                _diplomacyActionColumn.CustomMinimumSize = new Vector2(Math.Clamp(available * .27f, 300, 450), 0);
            }
        }
        // A phone has one active pane. Keep the initial and scale-change passes
        // complete, but do not walk hidden dossier cards on every list refresh.
        var onlyVisiblePane = SingleDiplomacyPane && !changed;
        if (full || changed) FitBranch(_diplomacyLayer);
        if (onlyVisiblePane && _diplomacyMobilePane != DiplomacyMobilePane.List) return;
        foreach (var row in _diplomacyRows)
        {
            if (row.Nation is null || !row.Select.Visible) continue;
            FitControl(row.Name); FitControl(row.Identity); FitControl(row.Stance); FitControl(row.Opinion);
            var targetRowHeight = MathF.Max(row.Select.CustomMinimumSize.Y,
                Ui.Metric("diplomacy.minimum_target_pixels", 32) / scale);
            if (MathF.Abs(row.Select.CustomMinimumSize.Y - targetRowHeight) > .5f)
                row.Select.CustomMinimumSize = new Vector2(0, targetRowHeight);
            var targetOpinionW = 48f / scale;
            if (MathF.Abs(row.Opinion.CustomMinimumSize.X - targetOpinionW) > .5f)
                row.Opinion.CustomMinimumSize = new Vector2(targetOpinionW, row.Opinion.CustomMinimumSize.Y);
            var flagHeight = MathF.Max(18, 18 / scale);
            if (row.Flag.GetChild(0) is TextureRect flag && flag.Texture is not null &&
                MathF.Abs(flag.CustomMinimumSize.Y - MathF.Round(flagHeight)) > .5f)
            {
                var size = new Vector2(MathF.Round(flagHeight * flag.Texture.GetWidth() / flag.Texture.GetHeight()), MathF.Round(flagHeight));
                flag.CustomMinimumSize = size;
                row.Flag.CustomMinimumSize = size + new Vector2(2, 2);
            }
            FitDiplomacyName(row);
        }

        // The warmed country pool can contain hundreds of flags and labels. Fit its four
        // retained labels directly above, not with a fresh whole-tree discovery per refresh.
        void FitBranch(Node node)
        {
            if (node == _diplomacyListRows) return;
            if (onlyVisiblePane &&
                (node == _diplomacyPageColumn || node == _diplomacyActionColumn || node == _diplomacyCountryColumn) &&
                node is Control { Visible: false }) return;
            if (node is Control control) FitControl(control);
            foreach (var child in node.GetChildren()) FitBranch(child);
        }
        void FitControl(Control control)
        {
            if (control is not (Label or Button or LineEdit)) return;
            if (!control.HasMeta("negotiation_base_font"))
                control.SetMeta("negotiation_base_font", control.GetThemeFontSize("font_size"));
            var authored = control.GetMeta("negotiation_base_font").AsInt32();
            var floor = Ui.Metric(authored >= 20 ? "diplomacy.minimum_heading_pixels" :
                authored <= 12 ? "diplomacy.minimum_caption_pixels" : "diplomacy.minimum_font_pixels",
                authored >= 20 ? 20 : authored <= 12 ? 12 : 14);
            var font = DecisionReadability.FontSize(authored, scale, preference, floor);
            if (control.GetThemeFontSize("font_size") != font) control.AddThemeFontSizeOverride("font_size", font);
            if (control is not (Button or LineEdit)) return;
            if (!control.HasMeta("negotiation_base_height"))
                control.SetMeta("negotiation_base_height", control.CustomMinimumSize.Y);
            var height = MathF.Max(control.GetMeta("negotiation_base_height").AsSingle(),
                Ui.Metric("diplomacy.minimum_target_pixels", 32) * preference / scale);
            if (MathF.Abs(control.CustomMinimumSize.Y - height) > .1f)
                control.CustomMinimumSize = new Vector2(control.CustomMinimumSize.X, height);
        }
    }

    private void OpenFirstDiplomacySearchResult()
    {
        var first = _diplomacyRows.FirstOrDefault(row => row.Nation is not null && row.Select.IsVisibleInTree());
        if (first is null) return;
        SelectDiplomacyNation(first.Nation);
        if (first.Select.IsVisibleInTree()) first.Select.GrabFocus();
        else if (_diplomacyDossierTabs.TryGetValue(_diplomacyDossierPage, out var tab) && tab.IsVisibleInTree())
            tab.GrabFocus();
    }

    private bool HandleDiplomacySearchShortcut(InputEventKey key)
    {
        if (_diplomacyLayer is not { Visible: true } ||
            _handbookLayer is { Visible: true } || _pauseMenuLayer is { Visible: true } ||
            _settingsLayer is { Visible: true } || _saveLoadLayer is { Visible: true } ||
            _developerConsoleLayer is { Visible: true } || _subjectsModalLayer is { Visible: true } ||
            _peaceLayer is { Visible: true } || _navigatorLayer is { Visible: true }) return false;
        if (key.Keycode == Key.Escape &&
            (GetViewport().GuiGetFocusOwner() == _diplomacySearch || GetViewport().GuiGetFocusOwner() == _diplomacyActionSearch))
        { CloseDiplomacyScreen(); return true; }
        if (!(key.CtrlPressed || key.MetaPressed) || key.AltPressed || Letter(key) != Key.F) return false;
        if (CompactDiplomacy)
            SelectDiplomacyMobilePane(key.ShiftPressed ? DiplomacyMobilePane.Actions : DiplomacyMobilePane.List);
        var search = key.ShiftPressed ? _diplomacyActionSearch : _diplomacySearch;
        if (search is null || !search.IsVisibleInTree()) return false;
        Ui.FocusInputIfDesktop(search); if (DealOrForce.Platform.PlatformProfile.Current?.IsTouchPrimary != true) search.SelectAll();
        return true;
    }
}
