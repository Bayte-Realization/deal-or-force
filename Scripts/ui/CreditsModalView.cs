using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Responsive Draft A (Sovereign Brass &amp; Parchment Slate) Credits &amp; Third-Party Attribution modal.
/// Shared by Main Menu and Pause Menu, adapting up to 960x640 on desktop and compact phone canvases.
/// Uses MenuChromeTheme / Ui.Colour tokens strictly with zero raw Color literals.
/// </summary>
internal sealed class CreditsModalView
{
    public enum CategoryFilter
    {
        All = 0,
        StudioAndAi = 1,
        EngineAndCode = 2,
        ArtFontsData = 3
    }

    public Control Root { get; }
    public PanelContainer Panel { get; }

    private readonly bool _isTouch;
    private readonly Action _onClose;
    private readonly VBoxContainer _cardsHost;
    private readonly ScrollContainer _scroll;
    private readonly Dictionary<CategoryFilter, Button> _tabButtons = new();
    private int _localizedRevision;
    private readonly Action _translateFrame;
    private readonly Dictionary<CategoryFilter, string> _tabKeys = new();
    private CategoryFilter _activeCategory = CategoryFilter.All;

    private CreditsModalView(Control parent, bool isTouch, Action onClose)
    {
        _isTouch = isTouch;
        _onClose = onClose;

        var veil = new ColorRect
        {
            Name = "CreditsVeil",
            Color = MenuChromeTheme.VeilColor,
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false
        };
        veil.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        parent.AddChild(veil);
        ChromePlateArt.AttachModalBackdrop(veil);
        Root = veil;
        // Cards stop normal event bubbling. Limit drag handling to the modal:
        // the shared controller ignores native scroll bars and hidden content.
        if (isTouch) TouchScrollController.EnsureInstalled(veil);

        var panel = new PanelContainer { Name = "CreditsPanel", ClipContents = true };
        MenuChromeTheme.StyleArchitecturalPlate(panel, brassCorners: true, padX: isTouch ? 18 : 26, padY: isTouch ? 14 : 20);
        ChromePlateArt.AttachSurfaceTexture(panel, "leather", 0.30f);
        panel.SetAnchorsPreset(Control.LayoutPreset.Center);
        panel.AnchorLeft = panel.AnchorTop = 0.5f;
        panel.AnchorRight = panel.AnchorBottom = 0.5f;
        panel.GrowHorizontal = Control.GrowDirection.Both;
        panel.GrowVertical = Control.GrowDirection.Both;
        veil.AddChild(panel);
        Panel = panel;

        var frame = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        frame.AddThemeConstantOverride("separation", isTouch ? 8 : 10);
        panel.AddChild(frame);

        // Header bar
        var headerRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        headerRow.AddThemeConstantOverride("separation", 10);
        frame.AddChild(headerRow);

        var titleCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        titleCol.AddThemeConstantOverride("separation", 2);
        headerRow.AddChild(titleCol);

        var heading = CreateLabel("", isTouch ? 22 : 24, MenuChromeTheme.BrassHi, serif: true);
        heading.HorizontalAlignment = HorizontalAlignment.Left;
        titleCol.AddChild(heading);

        var sub = CreateLabel("", 12, MenuChromeTheme.PaperDim);
        sub.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        titleCol.AddChild(sub);

        var closeBtn = CreatePillButton("×", () => _onClose?.Invoke(), 40, isTouch ? 40 : 34, primary: false);
        closeBtn.Name = "CreditsCloseButton";
        headerRow.AddChild(closeBtn);

        frame.AddChild(MenuChromeTheme.CreateEngravedRule("CreditsHeaderRule", 2f));

        // Category filter pills
        var tabs = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        tabs.AddThemeConstantOverride("h_separation", 8);
        tabs.AddThemeConstantOverride("v_separation", 6);
        frame.AddChild(tabs);

        AddTabButton(tabs, CategoryFilter.All, "credits.tab.all");
        AddTabButton(tabs, CategoryFilter.StudioAndAi, "credits.tab.studio_ai");
        AddTabButton(tabs, CategoryFilter.EngineAndCode, "credits.tab.engine");
        AddTabButton(tabs, CategoryFilter.ArtFontsData, "credits.tab.art_data");

        // Scrollable well
        var well = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            ClipContents = true
        };
        well.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(isTouch ? 10 : 14, isTouch ? 8 : 12));
        frame.AddChild(well);

        _scroll = new ScrollContainer
        {
            Name = "CreditsScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            FollowFocus = true
        };
        well.AddChild(_scroll);

        var scrollPad = new MarginContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scrollPad.AddThemeConstantOverride("margin_right", 10);
        scrollPad.AddThemeConstantOverride("margin_bottom", 6);
        _scroll.AddChild(scrollPad);

        _cardsHost = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _cardsHost.AddThemeConstantOverride("separation", 12);
        scrollPad.AddChild(_cardsHost);

        // Footer bar
        var footer = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        footer.AddThemeConstantOverride("separation", 12);
        frame.AddChild(footer);

        var noticeRef = CreateLabel("", 11, MenuChromeTheme.PaperFaint);
        noticeRef.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        noticeRef.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        noticeRef.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        footer.AddChild(noticeRef);

        var back = CreatePillButton("", () => _onClose?.Invoke(), 140, isTouch ? 44 : 40, primary: true);
        back.Name = "CreditsBackButton";
        footer.AddChild(back);

        _translateFrame = () =>
        {
            heading.Text = Loc.Get("Credits");
            sub.Text = Loc.Get("credits.subtitle");
            closeBtn.TooltipText = Ui.Tip(Loc.Get("Close"));
            noticeRef.Text = Loc.Get("credits.footer_notices");
            back.Text = Loc.Get("Back");
            foreach (var (category, key) in _tabKeys)
                _tabButtons[category].Text = Loc.Get(key);
        };
        RefreshTranslations();
        UpdateTabStates();
        Layout(parent.GetViewportRect().Size);
    }

    public static CreditsModalView Create(Control parent, bool isTouch, Action onClose) =>
        new(parent, isTouch, onClose);

    private void RefreshTranslations()
    {
        _translateFrame();
        RebuildCards();
        _localizedRevision = Loc.Revision;
    }

    public void Show()
    {
        // Both menus keep this modal hidden while settings and mod translations change.
        if (_localizedRevision != Loc.Revision)
            RefreshTranslations();
        Root.Visible = true;
        Root.MoveToFront();
        Layout(Root.GetViewportRect().Size);
        if (_tabButtons.TryGetValue(_activeCategory, out var btn) && GodotObject.IsInstanceValid(btn))
            btn.GrabFocus();
    }

    public void Hide()
    {
        Root.Visible = false;
    }

    public bool IsVisible => GodotObject.IsInstanceValid(Root) && Root.Visible;

    public void Layout(Vector2 viewportSize)
    {
        if (!GodotObject.IsInstanceValid(Panel)) return;
        var view = viewportSize.X > 100f && viewportSize.Y > 100f ? viewportSize : new Vector2(1280f, 720f);
        var maxHalfW = _isTouch ? 490f : 480f;
        var maxHalfH = _isTouch ? 310f : 320f;
        var marginX = _isTouch ? 24f : 40f;
        var marginY = _isTouch ? 20f : 36f;
        var halfW = Mathf.Max(180f, Mathf.Min(maxHalfW, (view.X - marginX) * 0.5f));
        var halfH = Mathf.Max(160f, Mathf.Min(maxHalfH, (view.Y - marginY) * 0.5f));
        Panel.OffsetLeft = -halfW;
        Panel.OffsetRight = halfW;
        Panel.OffsetTop = -halfH;
        Panel.OffsetBottom = halfH;
    }

    private void AddTabButton(HFlowContainer parent, CategoryFilter category, string key)
    {
        var btn = CreatePillButton("", () => SelectCategory(category), 0, _isTouch ? 38 : 32, primary: false);
        btn.Name = "CreditsTab_" + category;
        parent.AddChild(btn);
        _tabButtons[category] = btn;
        _tabKeys[category] = key;
    }

    private void SelectCategory(CategoryFilter category)
    {
        if (_activeCategory == category) return;
        _activeCategory = category;
        UpdateTabStates();
        RebuildCards();
        if (GodotObject.IsInstanceValid(_scroll)) _scroll.ScrollVertical = 0;
    }

    private void UpdateTabStates()
    {
        foreach (var (cat, btn) in _tabButtons)
        {
            if (!GodotObject.IsInstanceValid(btn)) continue;
            var active = cat == _activeCategory;
            MenuChromeTheme.StyleWellButton(btn, selected: active, fontSize: _isTouch ? 13 : 12);
        }
    }

    private void RebuildCards()
    {
        foreach (var child in _cardsHost.GetChildren())
        {
            _cardsHost.RemoveChild(child);
            child.QueueFree();
        }

        if (_activeCategory is CategoryFilter.All or CategoryFilter.StudioAndAi)
        {
            BuildStudioAuthorCard();
            BuildThanksCard();
            BuildAiCollaborationCard();
            BuildPrivacyCard();
        }
        if (_activeCategory is CategoryFilter.All or CategoryFilter.EngineAndCode)
        {
            BuildEngineRuntimesCard();
            BuildLibrariesAndToolsCard();
        }
        if (_activeCategory is CategoryFilter.All or CategoryFilter.ArtFontsData)
        {
            BuildArtFontsDataCard();
        }
    }

    private void BuildStudioAuthorCard()
    {
        var body = CreateSectionCard(Loc.Get("credits.sec.studio"), Loc.Get("credits.badge.gpl"), brassAccent: true);

        var leadRow = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        leadRow.AddThemeConstantOverride("separation", 4);
        body.AddChild(leadRow);

        var studioName = CreateLabel(Loc.Get("credits.studio.lead"), 16, MenuChromeTheme.Highlight, serif: true);
        studioName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        leadRow.AddChild(studioName);

        AddBodyParagraph(leadRow, Loc.Get("credits.studio.body"));
        AddBodyParagraph(leadRow, Loc.Get("credits.license.body"), MenuChromeTheme.PaperDim);
    }

    private void BuildThanksCard()
    {
        var body = CreateSectionCard(Loc.Get("credits.sec.thanks"), "Bayte Realization", brassAccent: true);
        var names = CreateLabel(Loc.Get("credits.thanks.team"), 16, MenuChromeTheme.Highlight, serif: true);
        names.Name = "CreditsTeamThanks";
        names.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        names.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        body.AddChild(names);
    }

    private void BuildPrivacyCard()
    {
        var body = CreateSectionCard(Loc.Get("credits.sec.privacy"), "", brassAccent: false);
        AddBodyParagraph(body, Loc.Get("credits.privacy.body"));
        AddBodyParagraph(body, "bayterealization@gmail.com", MenuChromeTheme.Highlight);
    }

    private void BuildAiCollaborationCard()
    {
        var body = CreateSectionCard(Loc.Get("credits.sec.ai"), Loc.Get("credits.badge.ai"), brassAccent: false);
        AddBodyParagraph(body, Loc.Get("credits.ai.body"));

        var chips = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        chips.AddThemeConstantOverride("h_separation", 6);
        chips.AddThemeConstantOverride("v_separation", 6);
        body.AddChild(chips);
        foreach (var tool in new[] { "Claude", "Gemini / Antigravity", "OpenAI Codex", "Creative Claw" })
            chips.AddChild(CreateChipBadge(tool));
    }

    private void BuildEngineRuntimesCard()
    {
        var body = CreateSectionCard(Loc.Get("credits.sec.engine"), Loc.Get("credits.badge.runtime"), brassAccent: false);

        var items = new[]
        {
            ("Godot Engine 4.8-stable", "MIT", Loc.Get("credits.eng.godot")),
            ("Jolt Physics / Godot Jolt", "MIT", Loc.Get("credits.eng.jolt")),
            (".NET 10 & WPF Launcher", "MIT", Loc.Get("credits.eng.dotnet")),
            ("F# / FSharp.Core", "MIT", Loc.Get("credits.eng.fsharp")),
            ("Rust — native/dof_kernels", "MIT / Apache-2.0", Loc.Get("credits.eng.rust")),
            ("Tracy Profiler / Tracy-CSharp", "BSD-3-Clause / MIT", Loc.Get("credits.eng.tracy")),
            ("LanguageKit (optional adapters)", "MIT / Permissive", Loc.Get("credits.eng.langkit"))
        };
        AddStructuredRows(body, items);
    }

    private void BuildLibrariesAndToolsCard()
    {
        var body = CreateSectionCard(Loc.Get("credits.sec.libraries"), Loc.Get("credits.badge.oss"), brassAccent: false);

        var runtimeLabel = CreateLabel(Loc.Get("credits.lib.managed_title"), 12, MenuChromeTheme.BrassHi, upper: true);
        body.AddChild(runtimeLabel);

        var libs = new[]
        {
            ("CommunityToolkit.HighPerformance · ZLinq · SimdLinq · DotNext · BitFaster.Caching · ZeroAlloc.Collections · RBush · K4os.Compression.LZ4 · YamlDotNet · System.IO.Hashing · System.Numerics.Tensors · Microsoft.IO.RecyclableMemoryStream",
                "MIT / BSD-2-Clause", Loc.Get("credits.lib.mit_desc")),
            ("Equativ.RoaringBitmaps · Ben.Demystifier", "Apache-2.0", Loc.Get("credits.lib.apache_desc"))
        };
        AddStructuredRows(body, libs);

        body.AddChild(MenuChromeTheme.CreateEngravedRule("CreditsPluginsRule", 1f));

        var editorLabel = CreateLabel(Loc.Get("credits.lib.editor_title"), 12, MenuChromeTheme.BrassHi, upper: true);
        body.AddChild(editorLabel);

        var chips = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipContents = true };
        chips.AddThemeConstantOverride("h_separation", 6);
        chips.AddThemeConstantOverride("v_separation", 6);
        body.AddChild(chips);
        foreach (var plugin in new[] { "Fennara", "GodotSteam", "LimboAI", "Dialogue Manager", "Ezcha Network", "Lit", "Godot AI", "Godot MCP Pro" })
            chips.AddChild(CreateChipBadge(plugin));
    }

    private void BuildArtFontsDataCard()
    {
        var body = CreateSectionCard(Loc.Get("credits.sec.data"), Loc.Get("credits.badge.open_data"), brassAccent: false);

        var entries = new[]
        {
            ("BayteSaybo · Source Serif 4", "SIL OFL-1.1", Loc.Get("credits.data.fonts")),
            ("Natural Earth · NASA Blue Marble & GEBCO/BODC · NOAA ETOPO 2022", "PD / NASA Credit", Loc.Get("credits.data.maps")),
            ("ESA GlobCover 2009", "© ESA 2010 & UCLouvain", Loc.Get("credits.data.globcover")),
            ("OpenHistoricalMap · Wikidata", "CC0", Loc.Get("credits.data.ohm_wd")),
            ("Maddison Project Database 2023 (Bolt & van Zanden)", "CC BY 4.0", Loc.Get("credits.data.maddison")),
            ("UN World Population Prospects 2024", "© 2024 UN · CC BY 3.0 IGO", Loc.Get("credits.data.unwpp")),
            ("World Bank Open Data / WDI", "CC BY 4.0", Loc.Get("credits.data.worldbank")),
            ("HYDE v3.5 (Copernicus / Utrecht University)", "CC BY 4.0", Loc.Get("credits.data.hyde")),
            ("US Govt ACDA WMEAT 1987", "17 U.S.C. § 105 · PD", Loc.Get("credits.data.acda")),
            ("aourednik/historical-basemaps", "GPL-3.0", Loc.Get("credits.data.basemaps")),
            ("Wikimedia Commons Flag Illustrators", "PD / CC0 / CC BY(-SA)", Loc.Get("credits.data.flags"))
        };
        AddStructuredRows(body, entries);
    }

    private VBoxContainer CreateSectionCard(string headingText, string badgeText, bool brassAccent)
    {
        var card = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel",
            ChromePlateArt.BuildCardWrapperStyle(14, 12, 14, 12) ?? MenuChromeTheme.GradientPlateBox(
                MenuChromeTheme.PlateTop,
                MenuChromeTheme.PlateBottom,
                brassAccent ? MenuChromeTheme.Brass : MenuChromeTheme.RuleLight,
                borderThickness: brassAccent ? 2 : 1));
        _cardsHost.AddChild(card);

        var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 8);
        card.AddChild(col);

        var topRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        topRow.AddThemeConstantOverride("separation", 8);
        col.AddChild(topRow);

        var title = CreateLabel(headingText, 16, MenuChromeTheme.BrassHi, serif: true);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        topRow.AddChild(title);

        if (!string.IsNullOrWhiteSpace(badgeText))
            topRow.AddChild(CreateChipBadge(badgeText, accent: brassAccent));

        col.AddChild(MenuChromeTheme.CreateEngravedRule("CreditsSectionRule", 1f));
        return col;
    }

    private static void AddStructuredRows(VBoxContainer parent, (string Name, string License, string Note)[] items)
    {
        foreach (var (name, license, note) in items)
        {
            var rowPanel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            rowPanel.AddThemeStyleboxOverride("panel", MenuChromeTheme.WellBox(10, 8));
            parent.AddChild(rowPanel);

            var col = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            col.AddThemeConstantOverride("separation", 3);
            rowPanel.AddChild(col);

            // Allocate the badge first so long library lists wrap within the remaining width.
            var header = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            header.AddThemeConstantOverride("separation", 8);
            col.AddChild(header);

            var nameLbl = CreateLabel(name, 13, MenuChromeTheme.Highlight, serif: false);
            nameLbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            nameLbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            header.AddChild(nameLbl);

            header.AddChild(CreateChipBadge(license));

            if (!string.IsNullOrWhiteSpace(note))
                AddBodyParagraph(col, note, MenuChromeTheme.PaperDim);
        }
    }

    private static void AddBodyParagraph(VBoxContainer parent, string text, Color? tint = null)
    {
        var lbl = CreateLabel(text, 13, tint ?? MenuChromeTheme.Paper);
        lbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        lbl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        parent.AddChild(lbl);
    }

    private static PanelContainer CreateChipBadge(string text, bool accent = false)
    {
        var chip = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        chip.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = Ui.Colour("surface.inset"),
            BorderColor = accent ? MenuChromeTheme.Brass : MenuChromeTheme.RuleLight,
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 3,
            ContentMarginBottom = 3
        });
        var lbl = CreateLabel(text, 11, accent ? MenuChromeTheme.BrassHi : MenuChromeTheme.PaperDim);
        lbl.AddThemeFontOverride("font", PresentationFonts.Tabular());
        chip.AddChild(lbl);
        return chip;
    }

    private static Label CreateLabel(string text, int size, Color colour, bool serif = false, bool upper = false)
    {
        var lbl = new Label
        {
            Text = upper ? text.ToUpperInvariant() : text,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        MenuChromeTheme.StyleExistingLabel(lbl, size, colour, serif: serif);
        return lbl;
    }

    private static Button CreatePillButton(string text, Action onPressed, int minW, int minH, bool primary)
    {
        var btn = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(minW, minH)
        };
        MenuChromeTheme.StyleWellButton(btn, selected: primary, fontSize: 13);
        btn.Pressed += onPressed;
        return btn;
    }
}
