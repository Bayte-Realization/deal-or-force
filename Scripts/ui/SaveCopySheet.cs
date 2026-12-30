// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Text;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

internal sealed class SaveCopySheet
{
    private readonly Label _message;
    private readonly Label _campaign;
    private readonly Label _details;
    private readonly Button _primary;
    private readonly Button _back;
    private Action _next;
    internal event Action Cancel;

    public Control Root { get; }
    public bool Active => GodotObject.IsInstanceValid(Root) && Root.IsInsideTree() && !Root.IsQueuedForDeletion();

    internal SaveCopySheet(Control parent, bool exporting, bool touch)
    {
        Root = new ColorRect
        {
            Name = "SaveCopySheet", Color = MenuChromeTheme.VeilColor, MouseFilter = Control.MouseFilterEnum.Stop
        };
        parent.AddChild(Root);
        Root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        if (touch) TouchScrollController.EnsureInstalled(Root);
        var body = Frame(Root, touch);
        var heading = Line(body, "CopyHeading", new Style(23, MenuChromeTheme.BrassHi, true));
        heading.Text = Caption(exporting ? "export_title" : "import_title");
        body.AddChild(MenuChromeTheme.CreateEngravedRule("CopyDivider", 1f));
        var page = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        body.AddChild(page);
        var rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 13);
        page.AddChild(rows);
        _campaign = Line(rows, "CopyName", new Style(20, MenuChromeTheme.Paper, true));
        _details = Line(rows, "CopyInfo", new Style(touch ? 16 : 15, MenuChromeTheme.PaperDim));
        _message = Line(rows, "CopyStatus", new Style(touch ? 18 : 16, MenuChromeTheme.Paper));
        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride("separation", 12);
        body.AddChild(actions);
        _back = ButtonFor(actions, "CopyBack", touch, () => Cancel?.Invoke());
        _primary = ButtonFor(actions, "CopyProceed", touch, () => _next?.Invoke());
        MenuChromeTheme.StylePrimaryCta(_primary, 16, serif: true);
    }

    private static VBoxContainer Frame(Control parent, bool touch)
    {
        var safe = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        parent.AddChild(safe);
        safe.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        if (touch) TouchSafeFrame.Protect(safe);
        var panel = new PanelContainer { Name = "CopyCard", ClipContents = true };
        MenuChromeTheme.StyleArchitecturalPlate(panel, padX: 22, padY: 18);
        safe.AddChild(panel);
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        void Fit()
        {
            panel.OffsetLeft = Math.Max(12f, (safe.Size.X - 670f) * .5f);
            panel.OffsetTop = Math.Max(12f, (safe.Size.Y - 346f) * .5f);
            panel.OffsetRight = -panel.OffsetLeft;
            panel.OffsetBottom = -panel.OffsetTop;
        }
        safe.Resized += Fit;
        Fit();
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 12);
        panel.AddChild(body);
        return body;
    }

    private readonly record struct Style(int Size, Color Ink, bool Serif = false);
    private static Label Line(Control parent, StringName name, Style style)
    {
        var line = new Label
        {
            Name = name, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore,
            AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled
        };
        MenuChromeTheme.StyleExistingLabel(line, style.Size, style.Ink, serif: style.Serif);
        parent.AddChild(line);
        return line;
    }

    private static Button ButtonFor(Control parent, StringName name, bool touch, Action press)
    {
        var button = new Button
        {
            Name = name, CustomMinimumSize = new Vector2(130, touch ? 58 : 44),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true
        };
        MenuChromeTheme.StyleWellButton(button, false, 16);
        button.Pressed += press;
        parent.AddChild(button);
        return button;
    }

    private static string Caption(string suffix) => Loc.Get("save.copy." + suffix);

    internal void Progress(bool checking)
    {
        Present(checking ? "checking" : "writing");
        _back.Disabled = !checking;
        _back.Text = Caption(checking ? "cancel" : "writing");
    }

    internal void Present(string status, string action = null, Action next = null)
    {
        _next = next;
        _message.Text = Caption(status);
        _primary.Visible = next != null;
        if (_primary.Visible) _primary.Text = Caption(action);
        _back.Text = Caption(next != null ? "cancel" : "done");
        _back.Disabled = false;
        _back.GrabFocus();
    }

    internal void Describe(SaveTransfer draft, bool import)
    {
        var save = draft.Metadata;
        _campaign.Text = Safe(save.ContinueLine());
        var map = MapCatalog.TryGet(save.MapId, out var pack) && pack.IsPlayable;
        var name = map ? pack.LocalizedName(Loc.Language) : save.MapId;
        var size = Loc.Format("save.copy.size", (draft.Bytes / 1048576d).ToString("0.##", Loc.InterfaceCulture));
        var details = $"{Safe(name)}  ·  {Safe(save.GameVersion)}  ·  {size}";
        if (import && !map) details += "\n" + Caption("map_missing");
        if (import && !string.IsNullOrEmpty(save.ModFingerprint)) details += "\n" + Caption("modded");
        _details.Text = details;
    }

    // Display imported metadata as bounded, inert text, including bidirectional languages.
    private static string Safe(string value)
    {
        var text = new StringBuilder();
        foreach (var rune in (value ?? "").EnumerateRunes())
        {
            if (text.Length >= 180) return text.Append('…').ToString();
            if (Rune.IsControl(rune) || rune.Value is 0x061C or >= 0x200E and <= 0x200F
                or >= 0x2028 and <= 0x202E or >= 0x2066 and <= 0x2069) continue;
            text.Append(rune.ToString());
        }
        return text.ToString();
    }
}
