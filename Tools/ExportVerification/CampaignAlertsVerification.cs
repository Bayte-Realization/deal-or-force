using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private readonly record struct AlertScreen(string Language, int Width, int Height);
    private readonly record struct MissionProbe(Nation Player, Nation Target, DiplomaticRelation Relation, bool Touch)
    {
        internal bool IsRunning => DiplomaticOutreach.Of(Relation, Player.Id) is not null;
    }

    private async Task VerifyCampaignAlerts(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var player = PrepareAlertScenario(game, world);
        await Wait(.3);
        foreach (var screen in new AlertScreen[]
        {
            new("russian", 1920, 1080), new("russian", 1280, 720),
            new("english", 1920, 1080), new("english", 1280, 720)
        })
            await VerifyAlertScreen(game, world, screen);

        await VerifyFoodWarning(game, world);
        VerifyResearchDelegation(game, player);
        Check(world.IsPaused, "verification campaign remains paused");
        await VerifyDiplomaticMissionInterface(game);
    }

    private static Nation PrepareAlertScenario(DealOrForceGame game, Campaign world)
    {
        var player = world.NationByTag("POL");
        world.ConfigureSinglePlayer(player.Id);
        world.IsPaused = true;
        player.Cabinet.Clear();
        AlertField("_selectedNation").SetValue(game, player);
        game.Call("FocusSelectedCapital");
        player.Market[Commodity.Food] = new MarketQuote
        {
            Commodity = Commodity.Food, Demand = 100, Production = 30, Satisfaction = .3f
        };
        game.Call("Refresh");
        game.Call("RefreshSituationRoom", true);
        return player;
    }

    private static FieldInfo AlertField(string name) =>
        typeof(DealOrForceGame).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;

    private async Task VerifyAlertScreen(DealOrForceGame game, Campaign world, AlertScreen screen)
    {
        var (lang, width, height) = screen;
        Loc.Language = lang;
        GetTree().Root.Size = new(width, height);
        game.Call("RefreshLocalisedText");
        game.Call("RefreshSituationRoom", true);
        await Wait(.4);
        var fingerprint = CampaignFingerprint.Of(world);
        var list = game.FindChild("CampaignAlerts", true, false) as Control;
        var next = game.FindChild("CampaignAlertNext", true, false) as CampaignHintButton;
        var rows = list?.FindChildren("CampaignAlertRow_*", "Button", true, false).OfType<CampaignHintButton>()
            .Where(b => b.Visible).ToArray();
        Check(list is not null && list.HasMeta("skin_layout") && list.GetMeta("skin_layout").AsString()=="hud.alerts",
            "the alert list is placed by its layout key hud.alerts: " + lang + width);
        if (list is null) return;

        CheckAlertRows(list, next, rows, screen);
        CheckAlertDock(game, list, screen);
        CheckAlertHints(game, rows);
        await Capture("alert-list-" + lang + "-" + width);
        if (rows.Length > 0) await VerifyAlertHover(rows[0], screen);
        game.Call("ToggleCampaignAlertList");
        await Wait(.2);
        var popup = game.FindChild("CampaignAlertPopup", true, false) as Control;
        Check(popup is { Visible: true } && !popup.GetGlobalRect().Intersects(list.GetGlobalRect()),
            "the full list opens beside the short one");
        await Capture("alerts-expanded-" + lang + "-" + width);
        Check(CampaignFingerprint.Of(world) == fingerprint, "opening the alert list is read-only");
        game.Call("ToggleCampaignAlertList");
    }

    private void CheckAlertRows(Control list, CampaignHintButton next, CampaignHintButton[] rows, AlertScreen screen)
    {
        Check(list.IsVisibleInTree() && next is { Visible: true } && next.GetIndex() == 0 && next.Text.Length > 0,
            "the alert list is on screen and \"Next\" is its first row: " + screen.Language + screen.Width);
        Check(rows.Length > 0 && rows.Length <= (int)Ui.Metric("hud.alerts.max_rows", 6) &&
            rows.All(b => b is { Glyph: not null, Dot.A: > 0 }),
            "every row has its glyph and severity dot, and no more rows than hud.alerts.max_rows: " + screen.Language + screen.Width);
        CheckAlertHitTargets(next, rows);
    }

    private void CheckAlertHitTargets(CampaignHintButton next, CampaignHintButton[] rows)
    {
        var all = next is null ? rows : rows.Prepend(next);
        Check(all.All(b => b.Glyph is null || new Rect2(Vector2.Zero, b.Size).Grow(.5f).Encloses(b.GlyphRect)),
            "every row's glyph sits inside its row");
        Check(all.All(b => b.GetGlobalRect().Size.Y >= 22 && b.Text.Length > 0),
            "rows are captioned and tall enough to hit");
    }

    private void CheckAlertDock(DealOrForceGame game, Control list, AlertScreen screen)
    {
        var plate = game.FindChild("DatePlate", true, false) as Control;
        var report = game.FindChild("StrategicOutliner", true, false) as Control;
        Check(plate is not null && list.GetGlobalRect().Position.Y >= plate.GetGlobalRect().End.Y - .5f,
            "the list starts under the date plate");
        Check(report is not { Visible: true } || !report.GetGlobalRect().Intersects(list.GetGlobalRect()),
            "the situation report docks under the list");
        if (report is { Visible: true } && game.FindChild("MapControls", true, false) is Control { Visible: true } bar)
            CheckRightHud(game, list, (report, bar), screen);
        Check(list.GetGlobalRect().End.X <= game.Size.X && list.GetGlobalRect().Position.Y > 0, "alert list fits viewport");
    }

    private void CheckRightHud(DealOrForceGame game, Control list, (Control Report, Control Bar) dock, AlertScreen screen)
    {
        var (lang, width, _) = screen;
        var (report, bar) = dock;
        var layout = game.VerificationRightHud();
        var scroll = report.FindChild("OutlinerScroll", true, false) as ScrollContainer;
        GD.Print($"RIGHT_HUD language={lang} width={width} alerts={list.GetGlobalRect()} report={report.GetGlobalRect()} bar={bar.GetGlobalRect()} scroll={scroll?.Size.Y} shared={layout.Linked} duplicate={layout.Duplicates} missing={layout.Missing}");
        Check(!report.GetGlobalRect().Intersects(bar.GetGlobalRect()) && !list.GetGlobalRect().Intersects(bar.GetGlobalRect()),
            "the report and hints leave the map tools unobstructed " + lang + width);
        Check(layout.Duplicates == 0 && layout.Missing == 0,
            "exactly one visible route per shared alert and report action " + lang + width);
        Check(scroll is { Visible: false } || scroll is { Size.Y: >= 32f },
            "the expanded report keeps a usable scroll area " + lang + width);
    }

    private void CheckAlertHints(DealOrForceGame game, CampaignHintButton[] rows)
    {
        Check(game.FindChild("HintClusterMust", true, false) is null && game.FindChild("CampaignBrief", true, false) is null,
            "the old strip of pictures and the blue Next bar are gone");
        Check(rows.Where(b => !b.Name.ToString().StartsWith("CampaignAlertRow_world_")).All(b =>
            !string.IsNullOrEmpty(b.TooltipText) &&
            b.TooltipText.Contains(Loc.Get("Left-click: open. Right-click: hide temporarily (urgent hints return tomorrow)."))),
            "all hint rows explain both mouse buttons");
        Check(new[] { "must", "should", "could", "important", "treasury", "good_food", "materials", "good_energy",
            "good_ammunition", "good_copper", "good_lithium", "good_sulfur", "research", "elections", "decision", "personnel",
            "alert_construction", "alert_supply", "diplomacy", "organisations", "wars", "alert_battle", "unrest", "alert_event" }
            .All(key => CampaignHintArt.Of(key) is AtlasTexture { Region.Size.X: > 0, Region.Size.Y: > 0 }),
            "all 24 generated symbols have nonempty cropped atlas regions");
    }

    private async Task VerifyAlertHover(CampaignHintButton hovered, AlertScreen screen)
    {
        GetViewport().NotifyMouseExited();
        GetViewport().NotifyMouseEntered();
        // The responsive HUD lives in a scaled CanvasLayer. Input belongs to the viewport.
        var mousePoint = hovered.GetGlobalTransformWithCanvas() * (hovered.Size * .5f);
        GetViewport().PushInput(new InputEventMouseMotion { Position = mousePoint }, true);
        await Wait(.9);
        Check(GetViewport().GuiGetHoveredControl() == hovered, "real viewport mouse motion reaches an alert row");
        await Capture("alert-hover-" + screen.Language + "-" + screen.Width);
        GetViewport().PushInput(new InputEventMouseMotion { Position = new Vector2(300, 300) }, true);
    }

    private async Task VerifyFoodWarning(DealOrForceGame game, Campaign world)
    {
        game.Call("ToggleCampaignAlertList");
        await Wait(.2);
        var hint = game.FindChild("CampaignHint_shortage_Food", true, false) as Button;
        Check(hint is { Visible: true }, "precise food warning is on the alert list");
        var fingerprint = CampaignFingerprint.Of(world);
        hint?.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true });
        Check(hint is { Visible: false } && CampaignFingerprint.Of(world) == fingerprint, "actual RMB hides hint without changing campaign");
        (game.FindChild("RestoreCampaignAlerts", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        Check(hint is { Visible: true }, "hidden hint can be restored immediately");
        hint?.EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.3);
        Check(game.FindChild("MarketSearch", true, false) is LineEdit search && search.Text == Loc.Get(CommodityCatalog.Get(Commodity.Food).Name),
            "actual LMB opens responsible commodity market");
        Check(CampaignFingerprint.Of(world) == fingerprint, "hint navigation does not execute a policy or offer");
    }

    private void VerifyResearchDelegation(DealOrForceGame game, Nation player)
    {
        game.Call("CloseSidePanel");
        game.Call("EnsureMapSelectionPanels");
        AlertField("_selectedNation").SetValue(game, player);
        AlertField("_countryDossierTab").SetValue(game, "Government");
        AlertField("_mapSelectionNation").SetValue(game, player);
        AlertField("_mapSelectionOpen").SetValue(game, true);
        game.Call("ShowMapSelectionContent");
        var research = game.FindChild("StaffPortfolio_research", true, false) as CheckButton;
        Check(research is not null, "country government card exposes research delegation");
        if (research is null) return;
        research.EmitSignal(BaseButton.SignalName.Toggled, false);
        Check(!Delegation.Holds(player, Delegation.Research), "actual staff switch revokes automatic research selection");
    }

    private async Task VerifyDiplomaticMissionInterface(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        var player = world.Player;
        var target = world.NationByTag("DEU");
        var relation = CampaignDiplomacy.Get(world, player.Id, target.Id);
        player.PoliticalPoints = 100;
        relation.LastActionDay = -30;
        var window = GetTree().Root;
        if (window.Mode != Window.ModeEnum.Windowed)
        {
            window.Mode = Window.ModeEnum.Windowed;
            await Wait(.15);
        }
        var mission = new MissionProbe(player, target, relation, Platform.PlatformProfile.Current?.IsTouchPrimary == true);
        foreach (var screen in new AlertScreen[]
        {
            new("english", 1920, 1080), new("russian", 1920, 1080),
            new("russian", 1280, 720), new("english", 1280, 720)
        })
            if (!await VerifyMissionPrice(game, window, mission, screen)) return;

        await VerifyMissionDispatch(game, world, mission);
        relation.LastActionDay = -30;
        game.Call("CloseDiplomacyScreen");
        VerifyMapMission(game, mission);
    }

    private async Task<bool> VerifyMissionPrice(DealOrForceGame game, Window window, MissionProbe mission, AlertScreen screen)
    {
        var (lang, width, height) = screen;
        game.Call("CloseDiplomacyScreen");
        window.Size = new(width, height);
        Loc.Language = lang;
        game.Call("RefreshLocalisedText");
        await Wait(.25);
        Check(window.Size.X == width, $"mission window {lang} requested {width} got {window.Size}");
        game.VerificationOpenDiplomacy(mission.Target.Tag);
        await Wait(.45);
        var viewport = game.GetViewport();
        viewport.NotifyMouseExited();
        viewport.NotifyMouseEntered();
        // The list intentionally defers action labels until the player opens Actions.
        if (game.FindChild("DiplomacyMobilePaneActions", true, false) is Button tab && tab.IsVisibleInTree())
        {
            await PressRosterTarget(tab, "DiplomacyMobilePaneActions", mission.Touch);
            await Wait(.28);
        }

        var button = game.FindChild("DiplomaticMissionOrder", true, false) as Button;
        var partner = game.FindChild("DiplomacyActionTarget", true, false) as Label;
        var usable = button is { Disabled: false } && button.IsVisibleInTree() && partner?.Text == mission.Target.DisplayName;
        Check(usable, "diplomatic mission has a usable real action: " + lang + width);
        if (!usable) return false;
        await ReadMissionPrice(game, mission, screen, (viewport, button));
        return true;
    }

    private static bool MissionPriceVisible(string text, string weekly) => text.Contains("180") && text.Contains(weekly);

    private async Task ReadMissionPrice(DealOrForceGame game, MissionProbe mission, AlertScreen screen,
        (Viewport Viewport, Button Button) target)
    {
        var (lang, width, _) = screen;
        var (viewport, button) = target;
        var touch = mission.Touch;
        string weekly = "1.5".Replace('.', Loc.Culture.NumberFormat.NumberDecimalSeparator[0]);
        GD.Print($"MISSION_PRICE {lang} {width} touch={touch} expected={weekly} tip={button.TooltipText.Replace('\n', ' ')}");
        Check(MissionPriceVisible(button.TooltipText, weekly), "diplomacy explains duration and weekly political price in the active locale");
        (game.FindChild("WideDiplomaticActionScroll", true, false) as ScrollContainer)?.EnsureControlVisible(button);
        await Wait(.1);
        var point = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
        viewport.PushInput(new InputEventMouseMotion { Position = point }, true);
        Check(viewport.GuiGetHoveredControl() == button, $"mission tooltip reachable {lang} {width}");
        var at = viewport.GetFinalTransform() * point;
        var credit = mission.Player.PoliticalPoints;
        if (touch) Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = at, Pressed = true });
        try
        {
            await Wait(.9);
            if (touch) Check(MissionPriceVisible(TooltipKeeper.VisibleTextFor(game), weekly), $"held mission shows its weekly price {lang} {width}");
            await Capture("diplomatic-mission-price-" + lang + "-" + width);
        }
        finally
        {
            if (touch)
            {
                Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = at, Pressed = false });
                await Wait(.18);
                TooltipKeeper.DismissFor(game);
            }
        }
        if (touch)
            Check(mission.Player.PoliticalPoints == credit && !mission.IsRunning,
                "reading the mission price cannot dispatch the mission");
        viewport.PushInput(new InputEventMouseMotion { Position = new Vector2(300, 300) }, true);
    }

    private async Task VerifyMissionDispatch(DealOrForceGame game, Campaign world, MissionProbe mission)
    {
        var player = mission.Player;
        var relation = mission.Relation;
        var action = game.FindChild("DiplomaticMissionOrder", true, false) as Button;
        var before = player.PoliticalPoints;
        var opinion = relation.Opinion;
        await PressRosterTarget(action, "send diplomatic mission", mission.Touch);
        await Wait(.25);
        Check(player.PoliticalPoints == before - world.Defines.DiplomaticMissionPoliticalCost && mission.IsRunning,
            "real diplomacy button dispatches and pays for the authoritative mission");
        Check(relation.Opinion == opinion, "real UI does not secretly grant instant goodwill");
        Check(action?.Text == Loc.Get("Recall diplomatic mission") && !action.Disabled,
            "running mission exposes recall instead of a duplicate dispatch");
        await PressRosterTarget(action, "recall diplomatic mission", mission.Touch);
        await Wait(.25);
        Check(!mission.IsRunning && player.PoliticalPoints == before - world.Defines.DiplomaticMissionPoliticalCost,
            "real recall stops the assignment with no refund or duplicate payment");
    }

    private void VerifyMapMission(DealOrForceGame game, MissionProbe mission)
    {
        // The map action must also work without the wide diplomacy screen's feedback label.
        var feedbackField = AlertField("_diplomacyFeedback");
        var oldFeedback = feedbackField.GetValue(game);
        feedbackField.SetValue(game, null);
        try
        {
            typeof(DealOrForceGame).GetMethod("ShowMapDiplomacyMenu", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(game, new object[] { mission.Target, new Vector2(500, 300) });
            var mapAction = game.FindChild("MapDiplomaticMission", true, false) as Button;
            Check(mapAction is { Disabled: false }, "floating map diplomacy exposes the same available mission");
            if (mapAction is null) return;
            mapAction.EmitSignal(BaseButton.SignalName.Pressed);
            Check(mission.IsRunning && mapAction.Text == Loc.Get("Recall diplomatic mission"),
                "map action pays and refreshes to recall without requiring the wide diplomacy screen");
            mapAction.EmitSignal(BaseButton.SignalName.Pressed);
            Check(!mission.IsRunning, "map action can recall the same real mission");
        }
        finally
        {
            feedbackField.SetValue(game, oldFeedback);
            game.Call("CloseMapDiplomacyMenu");
        }
    }
}

public partial class DealOrForceGame
{
    internal (int Linked, int Duplicates, int Missing) VerificationRightHud()
    {
        if (_outlinerCollapsed || _outliner is not { Visible: true }) return default;
        int duplicates = 0, missing = 0;
        foreach (var (id, row) in _reportLinks)
        {
            var top = HasVisibleAlertRow(id);
            if (top != row.IsVisibleInTree()) continue;
            if (top) duplicates++;
            else missing++;
        }
        return (_reportLinks.Count, duplicates, missing);
    }

    private bool HasVisibleAlertRow(string id) =>
        (_alertNextLine?.Id == id && _alertNext.IsVisibleInTree()) ||
        (_alertListButtons.TryGetValue(id, out var item) && item.IsVisibleInTree());
}
