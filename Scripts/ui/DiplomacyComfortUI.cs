using System;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private float _diplomacyComfortPixels = -1, _diplomacyComfortPreference = -1;

    // Keep the installed theme. A single set of inset plates serves all ordinary
    // letters in a rebuild, even if the campaign has years of correspondence.
    private static void FitDiplomacyButtonPlate(Button button, Button sample = null)
    {
        button.BeginBulkThemeOverride();
        try
        {
            foreach (var state in new[] { "normal", "hover", "pressed", "disabled", "hover_pressed" })
            {
                if (sample is not null) button.AddThemeStyleboxOverride(state, sample.GetThemeStylebox(state));
                else if (button.GetThemeStylebox(state)?.Duplicate() is StyleBox plate)
                {
                    plate.ContentMarginLeft = plate.ContentMarginRight = 6;
                    plate.ContentMarginTop = plate.ContentMarginBottom = 2;
                    button.AddThemeStyleboxOverride(state, plate);
                }
            }
        }
        finally { button.EndBulkThemeOverride(); }
    }

    private void ArrangeDiplomacyActionSearch(VBoxContainer actions)
    {
        var tools = new HBoxContainer { Name = "DiplomacyActionTools" };
        tools.AddThemeConstantOverride("separation", 12);
        actions.AddChild(tools);
        if (actions.GetNodeOrNull<VBoxContainer>("SectionRule_Diplomatic actions") is { } section)
        {
            section.Reparent(tools, false);
            section.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            section.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            _diplomacyActionTarget.Reparent(section, false);
            _diplomacyActionTarget.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _diplomacyActionTarget.ClipText = false;
        }
        _diplomacyActionSearch.Reparent(tools, false);
        _diplomacyActionSearch.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _diplomacyActionSearch.SizeFlagsStretchRatio = 1.4f;
        _diplomacyActionMatches.Reparent(tools, false);
        _diplomacyActionMatches.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _diplomacyActionMatches.SizeFlagsVertical = SizeFlags.ShrinkCenter;
    }

    private void ArrangeDiplomacyActionButtons()
    {
        // Pair adjacent commands in the same section. Leave the existing search
        // slots intact and give compound forms and their status lines full width.
        GridContainer pair = null;
        foreach (var (wrapper, content) in _diplomacyActionBlocks)
        {
            if (content is not Button button) { pair = null; continue; }
            // A hidden peace command still has a search wrapper. Start a fresh
            // row so it cannot push the ultimatum below the declaration of war.
            if (pair is null || button == _diplomacyWarButton)
            {
                pair = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                pair.AddThemeConstantOverride("h_separation", 8);
                pair.AddThemeConstantOverride("v_separation", 4);
                _diplomacyActionRows.AddChild(pair);
                _diplomacyActionRows.MoveChild(pair, wrapper.GetIndex());
            }
            wrapper.Reparent(pair, false);
            button.ClipText = false;
            button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            if (button == _diplomacyUltimatumButton) pair = null;
        }
        _diplomacyWarButton.Name = "DeclareWarWide";
        FitWarAndUltimatum(_diplomacyWarButton, _diplomacyUltimatumButton);
    }

    private static void FitWarAndUltimatum(Button war, Button ultimatum)
    {
        foreach (var button in new[] { war, ultimatum })
        {
            // Let the longer caption wrap and set the height of both targets.
            button.RemoveMeta("icon_caption_minimum");
            button.CustomMinimumSize = new Vector2(0, MathF.Max(44, button.CustomMinimumSize.Y));
            button.SizeFlagsVertical = SizeFlags.ExpandFill;
            button.ClipText = false;
            button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }
    }

    private void StyleDiplomacyCountrySelection(DiplomacyRow row)
    {
        var selected = row.Nation?.Id == _diplomacySelectedId;
        // Selection is a frame, not a tint over the country's actual flag.
        row.Select.Modulate = Colors.White;
        row.Select.AddThemeStyleboxOverride("normal", AtlasSurfaceSkin.LedgerRow(selected, row.Alternate));
        row.Select.AddThemeStyleboxOverride("hover", AtlasSurfaceSkin.LedgerRow(selected, row.Alternate, 1));
        row.Select.AddThemeStyleboxOverride("pressed", AtlasSurfaceSkin.LedgerRow(selected, row.Alternate, 2));
        row.Name.AddThemeColorOverride("font_color", Ui.Colour(selected ? "shell.brass_hi" : "shell.paper"));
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
            if (CompactDiplomacy)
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
            FitControl(row.InfluenceBadge);
            row.MinimumHeight = MathF.Max(44f, Ui.Metric("diplomacy.minimum_target_pixels", 32) / scale);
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

        // The visible rows already had their labels fitted above.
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
            if (IsTouchPrimaryUi) height = MathF.Max(height, 44);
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
        // An explicit keyboard shortcut should focus its target on a tablet
        // with a hardware keyboard too. Opening a pane by touch stays passive.
        search.GrabFocus();
        search.SelectAll();
        return true;
    }
}
