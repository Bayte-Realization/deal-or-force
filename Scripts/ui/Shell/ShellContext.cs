using System;
using System.Collections.Generic;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

/// <summary>
/// Narrow presentation context and instance-scoped material/font cache shared by all standalone
/// views of the Wave 2 campaign shell. Keeps every view class decoupled from DealOrForceGame and
/// avoids static GPU resource dictionaries that outlive a campaign scene.
/// </summary>
internal sealed class ShellContext
{
    private readonly Dictionary<string, FontVariation> _fontCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Texture2D> _textureCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StyleBox> _styleCache = new(StringComparer.Ordinal);

    public Control Root { get; set; }

    // Only the touch shell needs independently collapsible groups. Views keep
    // ownership of their visibility, keyboard prompts, alert queues and timers.
    internal Control NavigationRoot { get; private set; }
    internal Control ReportsRoot { get; private set; }
    internal Control LayersRoot { get; private set; }
    internal Control ArmiesRoot { get; private set; }

    internal void MountOrderGroups()
    {
        Control Group(string name)
        {
            if (PlatformProfile.Current?.IsTouchPrimary != true) return Root;
            var group = new Control { Name = name, MouseFilter = Control.MouseFilterEnum.Ignore };
            Root.AddChild(group);
            group.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            return group;
        }
        NavigationRoot = Group("CampaignNavigationGroup");
        ReportsRoot = Group("CampaignReportsGroup");
        LayersRoot = Group("CampaignLayersGroup");
        ArmiesRoot = Group("CampaignArmiesGroup");
    }

    public Func<Campaign> GetCampaign { get; set; }
    public Func<CampaignHudSnapshot> GetHudSnapshot { get; set; }
    public Func<GameDate> GetPresentationDate { get; set; }
    public Func<Vector2> GetViewportSize { get; set; }
    public Func<bool> IsPaused { get; set; }
    public Func<int> GetSpeed { get; set; }
    public Func<bool> IsObserverMode { get; set; }
    public Func<bool> IsFreeCameraMode { get; set; }
    public Func<bool> IsAnyModalOpen { get; set; }
    public Func<bool> IsProductionOpen { get; set; }
    public Func<string> GetOpenScreen { get; set; }
    public Func<StrategicMapMode> GetMapMode { get; set; }
    public Func<bool> IsFlatMap { get; set; }
    public Func<bool> IsShowcasePan { get; set; }
    public Func<bool> IsDirectorCamera { get; set; }
    public Func<float> GetViewDistance { get; set; }
    public Func<float> GetFlatZoom { get; set; }
    public Func<(float Latitude, float Longitude, float SpanDegrees)> GetCameraMinimapView { get; set; }
    public Func<IReadOnlyList<Army>> GetSelectedArmies { get; set; }
    public Func<Nation> GetSelectedNation { get; set; }
    public Func<ScenarioState> GetSelectedState { get; set; }
    public Func<int> GetSelectedProvinceId { get; set; }
    public Func<bool> CanNavigateBack { get; set; }

    public Action<string> OpenScreen { get; set; }
    public Action<int, Commodity> RevealHouseholdShortage { get; set; }
    public Action<VBoxContainer, Nation> AddReliefAction { get; set; }
    public Action<int> OpenPoliticalCareers { get; set; }
    public Action<string> ToggleScreen { get; set; }
    public Action<StrategicMapMode> SetMapMode { get; set; }
    public Action ToggleProjection { get; set; }
    public Action ToggleShowcasePan { get; set; }
    public Action ToggleNightLights { get; set; }
    public Action ToggleDirectorCamera { get; set; }
    /// <summary>Takes the player where an alert of theirs is dealt with, by the alert's id.</summary>
    public Action<string> FollowAlert { get; set; }
    /// <summary>Brings the map to a country's capital, by the country's id.</summary>
    public Action<int> ShowCountryOnMap { get; set; }
    public Action TogglePause { get; set; }
    public Action<int> SetSpeed { get; set; }
    public Action ShowPauseMenu { get; set; }
    public Action OpenDefconOverview { get; set; }
    public Action OpenWarLedger { get; set; }
    public Action<int> ShowWarDetail { get; set; }
    public Action OpenSovereignFinance { get; set; }
    public Action<int> OpenContractLoan { get; set; }
    public Action<int> OpenContractFund { get; set; }
    public Action OpenMonetaryPolicy { get; set; }
    public Action<int> OpenCountryRankings { get; set; }
    public Action<int> OpenRecruitment { get; set; }
    public Action ToggleNavigator { get; set; }
    public Action FocusOwnCapital { get; set; }
    public Action<int> ShowDealProvince { get; set; }
    public Action<float, float, float> FocusLatLon { get; set; }
    public Func<float, float, Vector2?> ProjectToScreen { get; set; }
    public Action<IReadOnlySet<int>> SetMergedVisibleArmies { get; set; }
    public Action<Army, bool> PickArmy { get; set; }
    public Action<Nation, ScenarioState, int> PickMapRegion { get; set; }
    public Action<string> ApplySetting { get; set; }
    public Action<string> PlayCue { get; set; }
    public Action<bool> ExecuteZeroBudget { get; set; }
    public Action PerformBatchUndo { get; set; }
    public Func<bool> NavigateBack { get; set; }
    public Action SplitSelectionInHalf { get; set; }
    public Action MergeSelectedArmies { get; set; }
    public Action ClearArmySelection { get; set; }
    public Action ClearRegionSelection { get; set; }
    public Action<int> HighlightNation { get; set; }
    public Action RefreshAll { get; set; }
    public Action OpenDealInbox { get; set; }
    public Func<int> GetIncomingDiplomaticCount { get; set; }
    internal Func<InboxNotice> GetMailNotice { get; set; }
    internal InboxNotice MailNotice(CampaignHudSnapshot hud)
    {
        if (IsObserverMode?.Invoke() == true) return default;
        if (CanReadCampaignLive?.Invoke() == true || hud is null)
            return GetMailNotice?.Invoke() ?? default;
        return hud is { Version: > 0, PlayerId: >= 0, ObserverMode: false } ? hud.Inbox : default;
    }
    public Func<bool> CanReadCampaignLive { get; set; }
    public Action<Nation, ScenarioState, Army> OpenNuclearStrikeTarget { get; set; }
    public Action<string, bool> DelegatePortfolio { get; set; }
    public Action<bool> DelegateAllPortfolios { get; set; }
    public Action OpenDoctrineScreen { get; set; }
    public Action<Nation> OpenDiplomacyFor { get; set; }
    public Func<PactIntent, Nation, string> ActOnPact { get; set; }
    public Action<int> OpenOrganizations { get; set; }
    public Action OpenFormableNations { get; set; }
    public Action<Nation> OpenPeaceConferenceFor { get; set; }
    public Action<Nation> OpenWarDeclarationFor { get; set; }
    public Action<Nation> OpenUltimatumFor { get; set; }
    public Func<MissionChoice, string> SendOrRecallMission { get; set; }
    public Action ToggleObserverMode { get; set; }
    public Action WatchWorld { get; set; }
    public Func<Nation> GetObservedNation { get; set; }
    public Func<bool> IsWatchingWorld { get; set; }
    public Func<string> GetObserverTransientNote { get; set; }
    public Action<int> OpenObservedMovement { get; set; }
    public Action<int> OpenDomesticMovement { get; set; }
    public Action OpenDomesticInfluenceLaw { get; set; }
    public Action OpenGrandProjects { get; set; }
    public Action OpenMapFilm { get; set; }
    /// <summary>A dialog the game put up by itself - an event, an offer - and the player has to answer.</summary>
    public Func<bool> IsGameDialogOpen { get; set; }
    /// <summary>A panel beside the map: a dossier, an army, a popover of the shell.</summary>
    public Func<bool> IsSidePanelOpen { get; set; }
    public Func<bool> DossierCoversHeadlines { get; set; }
    public Action OpenConstruction { get; set; }
    public Action CloseConstruction { get; set; }
    public Action<BuildingKind> BeginConstructionPlacement { get; set; }
    public Action<int> CancelConstruction { get; set; }
    public Action<int, BuildingKind, int> QueueConstructionInState { get; set; }
    public Action<int, BuildingKind> DemolishBuildingInState { get; set; }
    public Func<ScenarioState, BuildingKind, float?, (string Text, string Summary)> PreviewBuildingEffects { get; set; }
    public Action<ScenarioState> FocusState { get; set; }
    public Action<ICampaignCommand, bool> CommitImmediateCommand { get; set; }
    public Action<ScenarioState> OpenCapitalChooserForState { get; set; }
    public Action<ScenarioState> OpenRegionalLawsForState { get; set; }
    public Func<bool> IsTouchMode { get; set; }
    public Func<TouchTapMode> GetTouchTapMode { get; set; }
    public Action<TouchTapMode> SetTouchTapMode { get; set; }
    public Action PressTouchOrderMode { get; set; }
    public Func<bool> IsAssaultPreview { get; set; }
    public Func<bool> IsTouchStickyOrder { get; set; }
    public Func<bool> PrefersStickyOrder { get; set; }
    public Func<bool> IsChoosingArmies { get; set; }
    public Func<bool> CanTouchMarch { get; set; }

    public bool ExplicitRegionIconsToggle { get; set; }
    public bool AltKeycapsVisible { get; set; }
    public ConstructionCategory RegionBuildCategory { get; set; } = ConstructionCategory.All;
    public string PendingRegionActionKey { get; set; } = "";
    /// <summary>UI-only collapse memory per nation ID for the stability breakdown in the country dossier.</summary>
    public HashSet<int> CollapsedStabilityBreakdownNations { get; } = new();

    public Campaign World => GetCampaign?.Invoke();
    public CampaignHudSnapshot HudSnapshot => GetHudSnapshot?.Invoke();

    /// <summary>Compute the active viewport layout profile, preserving SafeArea on touch devices.</summary>
    public ShellLayoutProfile ResolveViewportProfile(bool atWar)
    {
        var vp = GetViewportSize();
        var touch = IsTouchMode?.Invoke() ?? (PlatformProfile.Current?.IsTouchPrimary == true);
        var sa = touch ? TouchSafeFrame.Read(vp) : default;
        return ShellLayout.ForViewport(vp.X, vp.Y, atWar, touch, sa.Left, sa.Top, sa.Right, sa.Bottom);
    }

    public void ClearCaches()
    {
        _fontCache.Clear();
        _styleCache.Clear();
    }

    public Font Font(string role, bool tabular = false)
    {
        var key = role + (tabular ? "|tnum" : "");
        if (_fontCache.TryGetValue(key, out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;

        var baseFont = PresentationFonts.For(role);
        var variation = new FontVariation { BaseFont = baseFont };
        if (tabular)
        {
            variation.OpentypeFeatures = new Godot.Collections.Dictionary
            {
                ["tnum"] = 1,
                ["lnum"] = 1
            };
        }
        _fontCache[key] = variation;
        return variation;
    }

    /// <summary>
    /// Loads a bundled or mod-overridden texture, falling back to direct disk image loading when
    /// running inside an un-imported worktree so 9-slices and icons never draw blank.
    /// </summary>
    public Texture2D LoadTexture(string resPath)
    {
        if (string.IsNullOrWhiteSpace(resPath)) return null;
        if (_textureCache.TryGetValue(resPath, out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;

        Texture2D loaded = null;
        if (ResourceLoader.Exists(resPath))
        {
            try { loaded = GD.Load<Texture2D>(resPath); }
            catch { loaded = null; }
        }
        if (loaded is null)
        {
            try
            {
                var disk = resPath.StartsWith("res://", StringComparison.Ordinal)
                    ? ProjectSettings.GlobalizePath(resPath)
                    : resPath;
                if (System.IO.File.Exists(disk))
                {
                    var img = Image.LoadFromFile(disk);
                    if (img is not null && !img.IsEmpty())
                        loaded = ImageTexture.CreateFromImage(img);
                }
            }
            catch { loaded = null; }
        }
        if (loaded is not null)
            _textureCache[resPath] = loaded;
        return loaded;
    }

    public Texture2D Icon(string spriteName)
    {
        if (string.IsNullOrWhiteSpace(spriteName)) return null;
        var clean = spriteName.StartsWith("icon_", StringComparison.Ordinal) ? spriteName : "icon_" + spriteName;
        var fallback = $"res://game/gfx/interface/icons/{clean}.png";
        var path = SpriteCatalog.TextureOf(clean, fallback);
        return LoadTexture(path);
    }

    public Func<string, Texture2D> ResolveFlag { get; set; }
    public Func<LeaderProfile, string, int, int, Control> BuildLeaderPortrait { get; set; }

    public Texture2D FlagTexture(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        if (ResolveFlag?.Invoke(tag) is { } resolved) return resolved;
        return LoadTexture($"res://game/gfx/flags/flag_{tag.ToLowerInvariant()}.png");
    }

    public Texture2D PaperTexture() =>
        LoadTexture(SpriteCatalog.TextureOf("shell_paper", "res://game/gfx/interface/shell/paper.jpg"));

    public StyleBox NineSlice(
        string frameName,
        int sliceMargin = 16,
        int contentLeft = 0,
        int contentTop = 0,
        int contentRight = 0,
        int contentBottom = 0,
        string fallbackBgToken = "shell.plate_bottom",
        string fallbackBorderToken = "shell.border",
        int fallbackRadius = 3)
    {
        var hiDpi = (GetViewportSize?.Invoke().X ?? 1920f) >= 1600f;
        var file = hiDpi ? $"{frameName}@2x.png" : $"{frameName}.png";
        var key = $"{file}|{sliceMargin}|{contentLeft},{contentTop},{contentRight},{contentBottom}";
        if (_styleCache.TryGetValue(key, out var cached)) return cached;

        var resPath = $"res://game/gfx/interface/shell/{file}";
        var tex = LoadTexture(resPath) ?? LoadTexture($"res://game/gfx/interface/shell/{frameName}.png");
        if (tex is not null)
        {
            var m = hiDpi ? sliceMargin * 2 : sliceMargin;
            var sb = new StyleBoxTexture
            {
                Texture = tex, TextureMarginLeft = m, TextureMarginTop = m, TextureMarginRight = m, TextureMarginBottom = m,
                ContentMarginLeft = contentLeft, ContentMarginTop = contentTop, ContentMarginRight = contentRight, ContentMarginBottom = contentBottom
            };
            _styleCache[key] = sb;
            return sb;
        }
        if (InterfaceSkin.Metric(InterfaceSkin.MaterialSwitch, 0f) >= 0.5f && Ui.Surface("plate") is { } matBox)
        {
            _styleCache[key] = matBox;
            return matBox;
        }
        var flat = new StyleBoxFlat
        {
            BgColor = Ui.Colour(fallbackBgToken), BorderColor = Ui.Colour(fallbackBorderToken),
            ContentMarginLeft = contentLeft, ContentMarginTop = contentTop, ContentMarginRight = contentRight, ContentMarginBottom = contentBottom,
            ShadowColor = new Color(0f, 0f, 0f, 0.4f), ShadowSize = 4, ShadowOffset = new Vector2(0f, 2f)
        };
        flat.SetBorderWidthAll(1);
        flat.SetCornerRadiusAll(fallbackRadius);
        _styleCache[key] = flat;
        return flat;
    }

    public StyleBox PressedWellStyle(bool underlineBottom = false, bool underlineLeft = false, int padX = 0, int padY = 0)
    {
        var key = $"pressed_well|{underlineBottom}|{underlineLeft}|{padX}|{padY}";
        if (_styleCache.TryGetValue(key, out var cached)) return cached;
        var box = new StyleBoxFlat
        {
            BgColor = Ui.Colour("shell.well_top"),
            BorderColor = underlineBottom || underlineLeft ? Ui.Colour("shell.paper") : Ui.Colour("shell.border"),
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = underlineBottom ? 3 : 1,
            BorderWidthLeft = underlineLeft ? 3 : 1,
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY
        };
        box.SetCornerRadiusAll(2);
        _styleCache[key] = box;
        return box;
    }

    public StyleBox BorderedBox(
        string bgToken = "shell.plate_bottom",
        string borderToken = "shell.engrave",
        int borderWidth = 1,
        int radius = 3,
        int padLeft = 8,
        int padTop = 7,
        int padRight = 8,
        int padBottom = 7)
    {
        var key = $"bordered_box|{bgToken}|{borderToken}|{borderWidth}|{radius}|{padLeft}|{padTop}|{padRight}|{padBottom}";
        if (_styleCache.TryGetValue(key, out var cached)) return cached;
        var box = new StyleBoxFlat
        {
            BgColor = Ui.Colour(bgToken),
            BorderColor = Ui.Colour(borderToken),
            ContentMarginLeft = padLeft,
            ContentMarginRight = padRight,
            ContentMarginTop = padTop,
            ContentMarginBottom = padBottom
        };
        box.SetBorderWidthAll(borderWidth);
        box.SetCornerRadiusAll(radius);
        _styleCache[key] = box;
        return box;
    }

    /// <summary>
    /// Deterministic hand-ruled pen stroke matching app.js ruled(x, y, w, seed) so dates, alerts,
    /// and dossier figures read like ink on ledger stock rather than flat digital hairlines.
    /// </summary>
    public static Control CreateRuledLine(int seed, string colourToken = "shell.ruled_stroke", float thickness = 1.5f, float height = 5f)
    {
        var line = new Control
        {
            CustomMinimumSize = new Vector2(0, height),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var lastSize = new Vector2(-1f, -1f);
        Vector2[] cachedPts = null;
        line.Draw += () =>
        {
            var sz = line.Size;
            var w = sz.X;
            if (w <= 6f) return;
            if (cachedPts is null || MathF.Abs(sz.X - lastSize.X) > 0.5f || MathF.Abs(sz.Y - lastSize.Y) > 0.5f)
            {
                lastSize = sz;
                long r = seed * 7919L + 104729L;
                float Next()
                {
                    r = (r * 9301L + 49297L) % 233280L;
                    return (float)(r / 233280.0 - 0.5);
                }
                var drift = Next() * 0.65f;
                var x0 = 1f + MathF.Abs(Next()) * 3f;
                var x1 = MathF.Max(x0 + 4f, w - 1f - MathF.Abs(Next()) * 4f);
                var midY = height * 0.5f;
                var pts = new List<Vector2> { new(x0, midY + Next() * 0.35f) };
                for (var t = x0 + 16f; t < x1; t += 16f + Next() * 5f)
                {
                    var y2 = midY + drift * MathF.Sin(t / MathF.Max(1f, w) * MathF.PI) + Next() * 0.3f;
                    pts.Add(new Vector2(t, y2));
                }
                pts.Add(new Vector2(x1, midY + Next() * 0.35f));
                cachedPts = pts.ToArray();
            }
            var col = Ui.Colour(colourToken, 0.86f);
            line.DrawPolyline(cachedPts, col, thickness, antialiased: true);
        };
        return line;
    }

    /// <summary>
    /// Creates a physical Alt-keycap badge (.kbd in style.css: #efe4c8 paper cap with #1c1916 bold ink).
    /// </summary>
    public PanelContainer CreateKeycapBadge(string keyLabel, bool compact = false)
    {
        var cap = new PanelContainer
        {
            Name = "ShellKbd_" + keyLabel,
            Visible = AltKeycapsVisible,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(compact ? 16 : 18, compact ? 16 : 18)
        };
        var box = new StyleBoxFlat
        {
            BgColor = Ui.Colour("shell.paper"),
            BorderColor = Ui.Colour("shell.paper_ghost"),
            BorderWidthBottom = 1,
            ContentMarginLeft = 4,
            ContentMarginRight = 4,
            ContentMarginTop = 0,
            ContentMarginBottom = 0,
            ShadowColor = new Color(0f, 0f, 0f, 0.55f),
            ShadowSize = 2,
            ShadowOffset = new Vector2(0f, 1f)
        };
        box.SetCornerRadiusAll(2);
        cap.AddThemeStyleboxOverride("panel", box);

        var lbl = new Label
        {
            Text = keyLabel,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        lbl.AddThemeFontOverride("font", Font("shell.sans", tabular: true));
        lbl.AddThemeFontSizeOverride("font_size", Ui.Text(compact ? 10 : 11));
        lbl.AddThemeColorOverride("font_color", Ui.Colour("shell.ink"));
        cap.AddChild(lbl);
        return cap;
    }

    public static void PlaceRect(Control control, ShellRect rect)
    {
        if (control is null) return;
        control.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        control.OffsetLeft = rect.X;
        control.OffsetTop = rect.Y;
        control.OffsetRight = rect.Right;
        control.OffsetBottom = rect.Bottom;
        control.Position = new Vector2(rect.X, rect.Y);
        control.Size = new Vector2(rect.W, rect.H);
    }

    /// <summary>
    /// Applies the shared top-left relief emboss shader (ui_relief.gdshader) to monochrome icons.
    /// </summary>
    public static void ApplyIconRelief(CanvasItem item, Color tint, float depth = 0.65f)
    {
        if (item is null) return;
        if (MaterialStyles.Relief(tint, depth) is { } shaderMat)
        {
            item.Material = shaderMat;
            item.Modulate = Colors.White;
        }
        else
        {
            item.Modulate = tint.A > 0f ? tint : MaterialStyles.IconTone("shell");
        }
    }

    /// <summary>
    /// Attaches a crisp architectural perimeter frame (dark outer hairline + primary ivory/white
    /// frame + subtle inner highlight) over chamfered or rectangular shell plates.
    /// </summary>
    public Control AttachPlateFrame(
        Control host,
        string colorToken = "shell.outliner_border",
        string widthMetric = "shell.outliner_border_width",
        float defaultWidth = 1.6f,
        float inset = 1.6f,
        float chamfer = 5.0f)
    {
        if (host is null) return null;
        if (host.GetNodeOrNull<Control>("ShellPlateFrame") is { } existing)
            return existing;

        var frame = new Control
        {
            Name = "ShellPlateFrame",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        frame.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        frame.Draw += () =>
        {
            var sz = frame.Size;
            if (sz.X <= 8f || sz.Y <= 8f) return;
            var strokeW = Math.Clamp(InterfaceSkin.Metric(widthMetric, defaultWidth), 0f, 4f);
            if (strokeW <= 0.05f) return;

            var outer = ChamferedRing(sz.X, sz.Y, 0.5f, chamfer);
            frame.DrawPolyline(outer, Ui.Colour("shell.border"), 1.0f, antialiased: true);

            var mainRing = ChamferedRing(sz.X, sz.Y, inset, MathF.Max(1.5f, chamfer - inset * 0.45f));
            frame.DrawPolyline(mainRing, Ui.Colour(colorToken), strokeW, antialiased: true);

            var glintPad = inset + strokeW * 0.85f;
            var innerRing = ChamferedRing(sz.X, sz.Y, glintPad, MathF.Max(1f, chamfer - glintPad * 0.45f));
            frame.DrawPolyline(innerRing, Ui.Colour("shell.paper", 0.14f), 0.9f, antialiased: true);
        };
        host.Resized += frame.QueueRedraw;
        host.AddChild(frame);
        return frame;
    }

    private static Vector2[] ChamferedRing(float w, float h, float pad, float chamfer)
    {
        var x0 = pad;
        var y0 = pad;
        var x1 = MathF.Max(x0 + 2f, w - pad);
        var y1 = MathF.Max(y0 + 2f, h - pad);
        var c = Math.Clamp(chamfer, 0f, MathF.Min(x1 - x0, y1 - y0) * 0.25f);
        if (c <= 0.5f)
            return new Vector2[] { new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1), new(x0, y0) };
        return new Vector2[]
        {
            new(x0 + c, y0), new(x1 - c, y0), new(x1, y0 + c), new(x1, y1 - c),
            new(x1 - c, y1), new(x0 + c, y1), new(x0, y1 - c), new(x0, y0 + c), new(x0 + c, y0)
        };
    }
}
