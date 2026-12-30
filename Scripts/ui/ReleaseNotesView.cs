// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>A local reader. The document language never changes the game's language.</summary>
internal sealed class ReleaseNotesView
{
    private readonly bool _touch;
    private readonly Button _english;
    private readonly Button _russian;
    private Button _selected;
    private readonly ScrollContainer _index;
    private readonly ScrollContainer _page;
    private readonly VBoxContainer _links = Column(5);
    private readonly VBoxContainer _text = Column(14);
    private readonly List<(Label Heading, Button Link)> _sections = new();
    private ColorRect _bookmark;

    internal static Control Open(Control parent, bool touch, Action back)
    {
        var veil = new ColorRect
        {
            Name = "ReleaseNotesVeil", Color = MenuChromeTheme.VeilColor,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        parent.AddChild(veil);
        veil.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        if (touch) TouchScrollController.EnsureInstalled(veil);

        var safe = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        veil.AddChild(safe);
        safe.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        if (touch) TouchSafeFrame.Protect(safe);
        var reader = new ReleaseNotesView(safe, touch, back);
        reader.Show(Loc.Language == "russian" ? reader._russian : reader._english);
        return veil;
    }

    private VBoxContainer Frame(Control safe)
    {
        var panel = new PanelContainer { Name = "ReleaseNotesPanel", ClipContents = true };
        MenuChromeTheme.StyleArchitecturalPlate(panel, padX: _touch ? 14 : 22, padY: _touch ? 12 : 18);
        safe.AddChild(panel);
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        void Fit()
        {
            panel.OffsetLeft = MathF.Max(12, (safe.Size.X - 1180) * .5f);
            panel.OffsetRight = -panel.OffsetLeft;
            panel.OffsetTop = MathF.Max(12, (safe.Size.Y - 920) * .5f);
            panel.OffsetBottom = -panel.OffsetTop;
        }
        safe.Resized += Fit;
        Fit();
        var frame = Column(10);
        panel.AddChild(frame);
        return frame;
    }

    private ReleaseNotesView(Control safe, bool touch, Action back)
    {
        _touch = touch;
        var frame = Frame(safe);
        var header = new HFlowContainer();
        header.AddThemeConstantOverride("h_separation", 10);
        header.AddThemeConstantOverride("v_separation", 6);
        frame.AddChild(header);
        var title = Text(Loc.Get("What's new"), 23, MenuChromeTheme.BrassHi, true);
        title.CustomMinimumSize = new Vector2(158, 0);
        title.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        header.AddChild(title);
        _english = ActionButton(header, "ReleaseEnglish", Loc.DisplayName("english"), () => Show(_english));
        _russian = ActionButton(header, "ReleaseRussian", Loc.DisplayName("russian"), () => Show(_russian));
        var close = ActionButton(header, "ReleaseBack", Loc.Get("Back"), back);
        MenuChromeTheme.StyleWellButton(close, true, 16);
        close.GrabFocus();

        frame.AddChild(MenuChromeTheme.CreateEngravedRule("ReleaseRule"));
        var content = ReadingArea(safe, frame);
        _index = Pane(content, "ReleaseIndex", _links, 1);
        _page = Pane(content, "ReleasePage", _text, 2.45f);
        _page.GetVScrollBar().ValueChanged += _ => FollowReading();
    }

    private static BoxContainer ReadingArea(Control safe, VBoxContainer frame)
    {
        var content = new BoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", 16);
        void Fit() => content.Vertical = safe.Size.X < 740;
        safe.Resized += Fit;
        Fit();
        frame.AddChild(content);
        return content;
    }

    private static ScrollContainer Pane(Control host, string name, VBoxContainer rows, float weight)
    {
        var well = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = weight
        };
        well.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(12, 10));
        host.AddChild(well);
        var scroll = new ScrollContainer
        {
            Name = name, FollowFocus = true,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        well.AddChild(scroll);
        scroll.AddChild(rows);
        return scroll;
    }

    private void Show(Button tab)
    {
        if (_selected == tab) return;
        _selected = tab;
        bool russian = tab == _russian;
        MenuChromeTheme.StyleTabButton(_english, !russian, 16);
        MenuChromeTheme.StyleTabButton(_russian, russian, 16);
        _sections.Clear();
        _bookmark = null;
        Clear(_links);
        Clear(_text);
        _links.AddChild(Text(Loc.Get("release.contents"), 16, MenuChromeTheme.BrassHi));
        var sections = ReleaseNotesText.Read(russian);
        if (sections.Count == 0) _text.AddChild(Text(Loc.Get("release.missing"), 17, MenuChromeTheme.Paper));
        for (int i = 0; i < sections.Count; i++) AddSection(sections[i], i);
        _page.ScrollVertical = _index.ScrollVertical = 0;
        if (_sections.Count > 0) MarkSection(_sections[0].Link);
    }

    private void FollowReading()
    {
        if (_sections.Count == 0 || !_page.IsInsideTree()) return;
        var bar = _page.GetVScrollBar();
        double offset = bar.Value;
        int i = _sections.Count - 1;
        if (offset <= 0) i = 0;
        else if (offset + bar.Page < bar.MaxValue - 1)
            while (i > 0 && _sections[i].Heading.Position.Y > offset + 1) i--;
        MarkSection(_sections[i].Link);
    }

    private void MarkSection(Button link)
    {
        if (!GodotObject.IsInstanceValid(link) || !link.IsInsideTree()) return;
        if (_bookmark?.GetParent() == link) return;
        if (_bookmark is null)
        {
            _bookmark = new ColorRect
            {
                Name = "ReleaseBookmark", Color = MenuChromeTheme.BrassHi,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            link.AddChild(_bookmark);
            _bookmark.AnchorBottom = 1;
            _bookmark.OffsetLeft = 3;
            _bookmark.OffsetRight = 7;
            _bookmark.OffsetTop = 6;
            _bookmark.OffsetBottom = -6;
        }
        else _bookmark.Reparent(link, keepGlobalTransform: false);
        _index.EnsureControlVisible(link);
    }

    private void AddSection(ReleaseNotesText.Section section, int number)
    {
        if (section.Level > 0)
        {
            bool major = section.Level <= 2;
            var heading = Text(section.Title, major ? 21 : 18, major ? MenuChromeTheme.BrassHi : MenuChromeTheme.Highlight, major);
            heading.Name = "ReleaseHeading" + number;
            _text.AddChild(heading);
            int entry = _sections.Count;
            var link = ActionButton(_links, "ReleaseLink" + number, section.Title, () =>
            {
                _page.ScrollVertical = (int)heading.Position.Y;
                MarkSection(_sections[entry].Link);
            });
            _sections.Add((heading, link));
            link.Alignment = HorizontalAlignment.Left;
            link.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            MenuChromeTheme.StyleWellButton(link, major, _touch ? 16 : 14);
        }
        if (section.Body.Length == 0) return;
        var body = Text(section.Body, _touch ? 18 : 16, MenuChromeTheme.Paper);
        body.Name = "ReleaseBody" + number;
        body.AddThemeConstantOverride("line_spacing", 4);
        _text.AddChild(body);
    }

    private Button ActionButton(Control host, StringName name, string text, Action action)
    {
        var button = new Button { Name = name, Text = text, CustomMinimumSize = new Vector2(_touch ? 110 : 92, _touch ? 62 : 40) };
        button.Pressed += action;
        host.AddChild(button);
        return button;
    }

    private static Label Text(string text, int size, Color ink, bool serif = false)
    {
        var label = new Label
        {
            Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore
        };
        MenuChromeTheme.StyleExistingLabel(label, size, ink, serif);
        return label;
    }

    private static VBoxContainer Column(int gap)
    {
        var column = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", gap);
        return column;
    }

    private static void Clear(Control rows)
    {
        foreach (var child in rows.GetChildren())
        {
            rows.RemoveChild(child);
            child.QueueFree();
        }
    }
}
