using System;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Mod windows (0.9.4.3): the windows enabled mods declared in <c>panels</c>, one workspace with a tab each.
///
/// A mod says what its window shows (<see cref="ModPanel"/>: sections, text, figures, bars, buttons) and this
/// draws it with the game's own pieces - the window head, the section rules, the type steps, the buttons - in
/// the shell's working area, so a mod's window looks like the game's, fits a phone at any interface size
/// (HeaderFit, WindowFit) and is translated through the same tables. The mod's builder runs here, on the
/// interface thread, inside a read of the world; it is called when the window opens, when a day passes while it
/// is open, and after each press. Opened from the pause menu's "Mod windows" and by <c>OpenScreen("Mods")</c>.
/// </summary>
public partial class DealOrForceGame
{
    private Control _modPanelsLayer;
    private HFlowContainer _modPanelTabs;
    private VBoxContainer _modPanelBody;
    private Label _modPanelNote;
    private string _modPanelOpen = "";
    private int _modPanelDay = -1;

    /// <summary>Whether any enabled mod has a window running for this world (the pause menu shows its button then).</summary>
    private bool HasModPanels => _modLoader is not null && _modLoader.LivePanels().Count > 0;

    private void BuildModPanelsScreen()
    {
        _modPanelsLayer = FullLayer("ModPanels");
        _modPanelsLayer.Visible = false;
        _hudLayer.AddChild(_modPanelsLayer);
        var shade = new ColorRect { Color = Ui.Colour("surface.overlay"), MouseFilter = MouseFilterEnum.Stop };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _modPanelsLayer.AddChild(shade);

        var panel = TexturedPanel(_modPanelsLayer);
        panel.Name = "ModPanelsWorkspacePanel";
        Ui.Place(panel, "modal.mods");
        var rows = PanelRows(panel, 22, 16, 9);
        var close = ActionButton("×", CloseModPanels, 38, 32);
        close.Name = "CloseModPanels";
        close.TooltipText = Ui.Tip(Tr("Close"));
        ScreenHeader(rows, "Mod windows",
            "What the enabled mods show: what is in a window is the mod's, how it looks is the game's.", false, close);
        _modPanelTabs = TabStrip(rows, "ModPanelTabs");
        _modPanelBody = ScrollingRowsIn(rows, "ModPanel");
        _modPanelNote = Title("", 12, Ui.Colour("text.accent_dim"));
        _modPanelNote.Name = "ModPanelNote";
        _modPanelNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _modPanelNote.Visible = false;
        rows.AddChild(_modPanelNote);

        // Once a second it asks whether a day has passed; a window that changes only when the day does
        // is drawn again only then, not every frame.
        var daily = new Timer { Name = "ModPanelDaily", WaitTime = 1.0, Autostart = true };
        daily.Timeout += () =>
        {
            if (_modPanelsLayer is { Visible: true } && _campaign is not null && _campaign.ElapsedDays != _modPanelDay)
                RenderModPanel();
        };
        _modPanelsLayer.AddChild(daily);
    }

    private void OpenModPanels() => OpenModPanels(null);

    private void OpenModPanels(string fullId)
    {
        if (_campaign is null || _modLoader is null || _hudLayer is null) return;
        EnsureScreen("mod_panels", BuildModPanelsScreen);
        var live = _modLoader.LivePanels();
        if (!string.IsNullOrEmpty(fullId) && live.Any(p => string.Equals(p.FullId, fullId, StringComparison.OrdinalIgnoreCase)))
            _modPanelOpen = fullId;
        else if (!live.Any(p => string.Equals(p.FullId, _modPanelOpen, StringComparison.OrdinalIgnoreCase)))
            _modPanelOpen = live.Count > 0 ? live[0].FullId : "";
        RebuildModPanelTabs();
        _modPanelNote.Visible = false;
        RaiseWorkspaceLayer(_modPanelsLayer);
        _openScreen = "Mods";
        UpdateScreenButtons();
        RenderModPanel();
    }

    private void CloseModPanels()
    {
        if (_modPanelsLayer is null) return;
        _modPanelsLayer.Visible = false;
        if (_openScreen == "Mods") _openScreen = "";
        UpdateScreenButtons();
    }

    private void RebuildModPanelTabs()
    {
        ClearRuntimeChildren(_modPanelTabs);
        foreach (var descriptor in _modLoader.LivePanels())
        {
            var id = descriptor.FullId;
            var tab = TabButton(_modPanelTabs, descriptor.Caption, () =>
            {
                _modPanelOpen = id;
                _modPanelNote.Visible = false;
                RebuildModPanelTabs();
                RenderModPanel();
            }, 150, string.Equals(id, _modPanelOpen, StringComparison.OrdinalIgnoreCase));
            tab.Name = "ModPanelTab_" + descriptor.ModId + "_" + descriptor.Id;
            tab.TooltipText = Ui.Tip(descriptor.ModId);
        }
    }

    /// <summary>Ask the mod what its window shows now and draw it. A builder that throws is a line in the window, not a crash.</summary>
    private void RenderModPanel()
    {
        if (_modPanelBody is null || _campaign is null || _modLoader is null) return;
        ClearRuntimeChildren(_modPanelBody);
        _modPanelDay = _campaign.ElapsedDays;
        if (_modPanelOpen.Length == 0)
        {
            _modPanelBody.AddChild(ModPanelParagraph(Tr("No enabled mod has a window. A mod declares one in its manifest under \"panels\".")));
            return;
        }
        ModPanel content = null;
        var error = "";
        var built = false;
        // Read first, then the loader's lock: the simulation thread takes the lock inside a day and never
        // waits for a read, so this order cannot deadlock.
        if (_campaign.TryEnterRead(100, true))
        {
            try { built = _modLoader.TryBuildPanel(_modPanelOpen, out content, out error); }
            finally { _campaign.ExitRead(); }
        }
        else
        {
            error = Tr("The world is busy; the window is drawn again in a moment.");
            _modPanelDay = -1;
        }
        if (!built || content is null)
        {
            _modPanelBody.AddChild(ModPanelParagraph(Tr(error)));
            return;
        }

        if (content.Title.Length > 0)
        {
            var title = Title(Tr(content.Title), 18, Ui.Colour("shell.paper"));
            title.Name = "ModPanelTitle";
            title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _modPanelBody.AddChild(title);
        }
        if (content.Subtitle.Length > 0)
            _modPanelBody.AddChild(ModPanelParagraph(Tr(content.Subtitle), "shell.paper_muted"));

        foreach (var block in content.Blocks)
        {
            switch (block.Kind)
            {
                case ModPanelBlockKind.Section:
                    SectionRule(_modPanelBody, Tr(block.Text));
                    break;
                case ModPanelBlockKind.Text:
                    _modPanelBody.AddChild(ModPanelParagraph(Tr(block.Text)));
                    break;
                case ModPanelBlockKind.Figure:
                {
                    var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    row.AddThemeConstantOverride("separation", 12);
                    var label = RowLabel(Tr(block.Text), 13, Ui.Colour("text.body"));
                    label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    label.ClipText = true;
                    label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                    row.AddChild(label);
                    var value = RowLabel(Tr(block.Value), 13, Ui.Colour("shell.paper"));
                    value.HorizontalAlignment = HorizontalAlignment.Right;
                    row.AddChild(value);
                    _modPanelBody.AddChild(row);
                    break;
                }
                case ModPanelBlockKind.Bar:
                {
                    var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                    row.AddThemeConstantOverride("separation", 12);
                    var label = RowLabel(Tr(block.Text), 13, Ui.Colour("text.body"), 220);
                    label.ClipText = true;
                    label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                    row.AddChild(label);
                    var bar = new ProgressBar
                    {
                        MinValue = 0, MaxValue = 1, Step = 0.001, Value = block.Share, ShowPercentage = false,
                        SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter,
                        CustomMinimumSize = new Vector2(80, 10), MouseFilter = MouseFilterEnum.Ignore
                    };
                    bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = Ui.Colour("surface.inset") });
                    bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = Ui.Colour("shell.brass_hi") });
                    row.AddChild(bar);
                    if (block.Value.Length > 0)
                    {
                        var value = RowLabel(Tr(block.Value), 13, Ui.Colour("shell.paper"), 72);
                        value.HorizontalAlignment = HorizontalAlignment.Right;
                        row.AddChild(value);
                    }
                    _modPanelBody.AddChild(row);
                    break;
                }
                case ModPanelBlockKind.Button:
                {
                    var actionId = block.ActionId;
                    var button = ActionButton(block.Text, () => PressModPanel(actionId), 0, 34);
                    button.Disabled = !block.Enabled || ObserverUiRules.IsObserving(_campaign, _observerMode);
                    button.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
                    _modPanelBody.AddChild(button);
                    break;
                }
            }
        }
    }

    private void PressModPanel(string actionId)
    {
        if (_modLoader is null || _campaign is null) return;
        var note = "";
        if (_campaign.TryEnterRead(100, true))
        {
            try { _modLoader.TryPressPanel(_modPanelOpen, actionId, out note); }
            finally { _campaign.ExitRead(); }
        }
        else note = Tr("The world is busy; press again in a moment.");
        _modPanelNote.Text = Tr(note);
        _modPanelNote.Visible = !string.IsNullOrWhiteSpace(note);
        RenderModPanel();
    }

    private Label ModPanelParagraph(string text, string colour = "text.body")
    {
        var label = Title(text, 13, Ui.Colour(colour));
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return label;
    }
}
