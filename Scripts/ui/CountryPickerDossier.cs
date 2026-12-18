using System;
using System.Collections.Generic;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>
/// Country colours, executive and a two-column ledger. All content can grow
/// vertically within the picker's scroll area, independently of the start button.
/// </summary>
internal sealed class CountryPickerDossier
{
    private const float FlagMaxWidth = 96f;
    private const float FlagMaxHeight = 64f;
    private const int MaxChips = 8;

    private readonly List<StatChip> _chips = new(MaxChips);
    private readonly Label _detail;
    private readonly ColorRect _countryColour;
    private int _selectedStat = -1;

    internal VBoxContainer Root { get; }
    internal PanelContainer FlagPocket { get; }
    internal Label NameLabel { get; }
    internal Label TierLabel { get; }
    internal Label PrestigeLabel { get; }
    internal VBoxContainer LeaderBox { get; }
    internal PanelContainer LeaderWell { get; }
    internal Label IdentityLabel { get; }
    internal Label LocationLabel { get; }

    internal CountryPickerDossier()
    {
        Root = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        Root.AddThemeConstantOverride("separation", 8);

        var header = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        header.AddThemeConstantOverride("separation", 10);
        Root.AddChild(header);

        FlagPocket = MenuChromeTheme.CreateFlagPocket("SRB", null, FlagMaxWidth, FlagMaxHeight);
        FlagPocket.Name = "PickerFlagPocket";
        header.AddChild(FlagPocket);

        var titles = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
        };
        titles.AddThemeConstantOverride("separation", 2);
        header.AddChild(titles);

        NameLabel = new Label
        {
            Name = "PickerCountryName",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        MenuChromeTheme.StyleExistingLabel(NameLabel, 22, MenuChromeTheme.Paper, serif: true);
        titles.AddChild(NameLabel);

        var tierPill = new PanelContainer
        {
            Name = "PickerTierPill",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        tierPill.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        titles.AddChild(tierPill);

        TierLabel = new Label
        {
            Name = "PickerCountryTier",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        MenuChromeTheme.StyleExistingLabel(TierLabel, 13, MenuChromeTheme.BrassHi, tabular: true);
        var tier = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        tier.AddThemeConstantOverride("separation", 6);
        tierPill.AddChild(tier);
        // A swatch connects the flag and the exact fill the player sees on the map.
        _countryColour = new ColorRect
        {
            Name = "PickerMapColour", CustomMinimumSize = new Vector2(15, 10),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        tier.AddChild(_countryColour);
        tier.AddChild(TierLabel);

        PrestigeLabel = new Label
        {
            Name = "PickerCountryPrestige",
            Text = "",
            Visible = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        MenuChromeTheme.StyleExistingLabel(PrestigeLabel, 12, MenuChromeTheme.PaperDim, tabular: true);
        titles.AddChild(PrestigeLabel);

        Root.AddChild(MenuChromeTheme.CreateHairlineRule("PickerDossierRule", 1f));

        LeaderWell = new PanelContainer
        {
            Name = "PickerLeaderWell",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        LeaderWell.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(10, 8));
        Root.AddChild(LeaderWell);

        LeaderBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        LeaderBox.AddThemeConstantOverride("separation", 3);
        LeaderWell.AddChild(LeaderBox);

        var grid = new GridContainer
        {
            Name = "PickerStatGrid",
            Columns = 2,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        grid.AddThemeConstantOverride("h_separation", 0);
        grid.AddThemeConstantOverride("v_separation", 0);
        Root.AddChild(grid);

        for (var i = 0; i < MaxChips; i++)
        {
            var chip = BuildChip(i);
            _chips.Add(chip);
            grid.AddChild(chip.Frame);
        }

        _detail = new Label
        {
            Name = "PickerStatDetail", Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        MenuChromeTheme.StyleExistingLabel(_detail, 13, MenuChromeTheme.BrassHi, tabular: true);
        Root.AddChild(_detail);
        Root.AddChild(MenuChromeTheme.CreateHairlineRule("PickerStatsRule", 0));
        IdentityLabel = new Label
        {
            Name = "PickerIdentityNote",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        MenuChromeTheme.StyleExistingLabel(IdentityLabel, 13, MenuChromeTheme.PaperDim);
        Root.AddChild(IdentityLabel);

        LocationLabel = new Label
        {
            Name = "PickerMapLocation",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        MenuChromeTheme.StyleExistingLabel(LocationLabel, 12, MenuChromeTheme.PaperFaint);
        Root.AddChild(LocationLabel);
    }

    internal void SetNationHeader(
        string displayName,
        string tierLine,
        string tag,
        Texture2D flagTexture,
        string prestigeLine = "",
        string prestigeTip = "",
        string mapColour = "")
    {
        _countryColour.Color = Color.FromString(mapColour ?? "", MenuChromeTheme.Brass);
        NameLabel.Text = displayName;
        NameLabel.TooltipText = Ui.Tip(displayName);
        TierLabel.Text = tierLine;
        TierLabel.TooltipText = Ui.Tip(tierLine);
        var hasPrestige = !string.IsNullOrWhiteSpace(prestigeLine);
        PrestigeLabel.Text = prestigeLine;
        PrestigeLabel.Visible = hasPrestige;
        PrestigeLabel.TooltipText = hasPrestige ? Ui.Tip(string.IsNullOrWhiteSpace(prestigeTip) ? prestigeLine : prestigeTip) : "";
        MenuChromeTheme.UpdateFlagPocket(FlagPocket, tag, flagTexture, FlagMaxWidth, FlagMaxHeight);
    }

    internal void SetStats(IReadOnlyList<(string Caption, string Value)> items, string identityBrief = "", IReadOnlyList<string> tooltips = null)
    {
        _selectedStat = -1;
        _detail.Hide();
        for (var i = 0; i < _chips.Count; i++)
        {
            var chip = _chips[i];
            if (i < items.Count)
            {
                var (caption, value) = items[i];
                chip.Frame.Visible = true;
                chip.Caption.Text = caption.ToUpperInvariant();
                chip.Value.Text = value;
                var customTip = tooltips is not null && i < tooltips.Count ? tooltips[i] : "";
                var tip = string.IsNullOrWhiteSpace(customTip) ? $"{caption}{DealOrForce.Simulation.Loc.Colon}{value}" : customTip;
                chip.Action.TooltipText = Ui.Tip(tip);
                chip.Action.AccessibilityName = tip;
                chip.Action.SetPressedNoSignal(false);
                var role = items.Count == 4 ? MovementIcons[i] : CountryIcons[i];
                if (chip.Icon.Name != role)
                {
                    chip.Icon.Name = role;
                    var sprite = "icon_" + CampaignUiCatalog.Icon("picker." + role, role);
                    var path = SpriteCatalog.TextureOf(sprite, $"res://game/gfx/interface/icons/{sprite}.png");
                    chip.Icon.Texture = !string.IsNullOrEmpty(path) && ResourceLoader.Exists(path)
                        ? GD.Load<Texture2D>(path) : null;
                    chip.Icon.Visible = chip.Icon.Texture is not null;
                }
            }
            else
            {
                chip.Frame.Visible = false;
            }
        }

        if (!string.IsNullOrWhiteSpace(identityBrief))
        {
            IdentityLabel.Text = identityBrief;
            IdentityLabel.Visible = true;
        }
        else
        {
            IdentityLabel.Text = "";
            IdentityLabel.Visible = false;
        }
    }

    /// <summary>
    /// Harmonizes borrowed HUD child blocks (such as the compact executive header) into the
    /// picker's neutral alabaster-and-titanium palette without duplicating their construction logic.
    /// </summary>
    internal static void WarmSubtree(Node root)
    {
        if (root is null) return;
        foreach (var child in root.GetChildren())
        {
            if (child is Label label)
            {
                var current = label.HasThemeColorOverride("font_color")
                    ? label.GetThemeColor("font_color")
                    : MenuChromeTheme.Paper;
                var target = current.B > current.R + 0.08f || current.R > current.B + 0.14f
                    ? (label.GetThemeFontSize("font_size") >= 14 ? MenuChromeTheme.Paper : MenuChromeTheme.BrassHi)
                    : current.R < 0.55f ? MenuChromeTheme.PaperFaint
                    : MenuChromeTheme.PaperDim;
                label.AddThemeColorOverride("font_color", target);
                // Long cabinet lines and names must remain readable without a mouse.
                label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                // Wrapped labels that inherit the HUD's ellipsis can shrink to one pixel in a VBox.
                label.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
                label.ClipText = false;
                if (label.GetThemeFontSize("font_size") < Ui.Text(12))
                    label.AddThemeFontSizeOverride("font_size", Ui.Text(12));
            }
            else if (child is PanelContainer panel)
            {
                if (panel.GetThemeStylebox("panel") is StyleBoxFlat flat &&
                    (flat.BorderWidthLeft > 0 || flat.BorderWidthTop > 0 || flat.BorderWidthRight > 0 || flat.BorderWidthBottom > 0))
                {
                    var neutral = (StyleBoxFlat)flat.Duplicate();
                    neutral.BgColor = MenuChromeTheme.WellTop;
                    neutral.BorderColor = MenuChromeTheme.Brass;
                    panel.AddThemeStyleboxOverride("panel", neutral);
                }
            }
            WarmSubtree(child);
        }
    }

    private static readonly string[] CountryIcons =
        { "shell_capital", "population", "gdp", "economy", "treasury", "stability", "region", "military" };
    private static readonly string[] MovementIcons = { "shell_capital", "population", "stability", "treasury" };

    private StatChip BuildChip(int index)
    {
        var frame = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 58 : 51),
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        // One ruled ledger, without a separate raised box around each number.
        frame.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = index / 2 % 2 == 0 ? MenuChromeTheme.BodyBottom : MenuChromeTheme.BodyTop,
            BorderColor = MenuChromeTheme.RuleLight, BorderWidthLeft = index % 2, BorderWidthTop = 1
        });
        var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        inset.AddThemeConstantOverride("margin_left", 9);
        inset.AddThemeConstantOverride("margin_right", 6);
        inset.AddThemeConstantOverride("margin_top", 4);
        inset.AddThemeConstantOverride("margin_bottom", 4);
        frame.AddChild(inset);
        var line = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        line.AddThemeConstantOverride("separation", 8);
        inset.AddChild(line);
        var icon = new TextureRect
        {
            CustomMinimumSize = new Vector2(18, 18), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore, Modulate = MenuChromeTheme.BrassHi
        };
        line.AddChild(icon);
        var pair = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore };
        pair.AddThemeConstantOverride("separation", 1);
        line.AddChild(pair);
        var caption = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = Control.MouseFilterEnum.Ignore };
        MenuChromeTheme.StyleExistingLabel(caption, 11, MenuChromeTheme.PaperFaint);
        caption.AddThemeFontOverride("font", MenuChromeTheme.TrackedCaps());
        pair.AddChild(caption);
        var value = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = Control.MouseFilterEnum.Ignore };
        MenuChromeTheme.StyleExistingLabel(value, 16, MenuChromeTheme.Paper, tabular: true);
        pair.AddChild(value);

        // A real button cancels on scroll and works by keyboard as well as touch.
        var action = new Button { Name = $"PickerStat{index}", ToggleMode = true, Flat = true,
            MouseFilter = Control.MouseFilterEnum.Pass, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        var empty = new StyleBoxEmpty();
        var highlight = new StyleBoxFlat { BgColor = MenuChromeTheme.BrassHi with { A = .09f },
            BorderColor = MenuChromeTheme.Brass, BorderWidthBottom = 2 };
        action.AddThemeStyleboxOverride("normal", empty);
        action.AddThemeStyleboxOverride("hover", highlight);
        action.AddThemeStyleboxOverride("hover_pressed", highlight);
        action.AddThemeStyleboxOverride("pressed", highlight);
        action.AddThemeStyleboxOverride("focus", MenuChromeTheme.FocusBox());
        action.Pressed += () => ToggleDetail(index);
        frame.AddChild(action);
        return new StatChip(frame, caption, value, icon, action);
    }

    private void ToggleDetail(int index)
    {
        if (_selectedStat >= 0 && _selectedStat != index)
            _chips[_selectedStat].Action.SetPressedNoSignal(false);
        _selectedStat = _chips[index].Action.ButtonPressed ? index : -1;
        _detail.Visible = _selectedStat >= 0;
        if (!_detail.Visible) return;
        _detail.Text = _chips[index].Action.AccessibilityName;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(_detail) || !_detail.IsVisibleInTree()) return;
            for (var node = _detail.GetParent(); node is not null; node = node.GetParent())
                if (node is ScrollContainer scroll) { scroll.EnsureControlVisible(_detail); break; }
        }).CallDeferred();
    }

    private readonly record struct StatChip(PanelContainer Frame, Label Caption, Label Value,
        TextureRect Icon, Button Action);
}
