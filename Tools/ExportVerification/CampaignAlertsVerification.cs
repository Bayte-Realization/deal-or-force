using System;
using System.Linq;
using System.Threading.Tasks;
using System.Reflection;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyCampaignAlerts(DealOrForceGame game)
    {
        var world=game.VerificationWorld; var n=world.NationByTag("POL"); world.ConfigureSinglePlayer(n.Id);
        world.IsPaused=true; n.Cabinet.Clear();
        typeof(DealOrForceGame).GetField("_selectedNation",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(game,n);
        game.Call("FocusSelectedCapital");
        n.Market[Commodity.Food]=new MarketQuote { Commodity=Commodity.Food,Demand=100,Production=30,Satisfaction=.3f };
        game.Call("Refresh"); game.Call("RefreshSituationRoom",true); await Wait(.3);
        foreach (var (lang,width,height) in new[]{("russian",1920,1080),("russian",1280,720),("english",1920,1080),("english",1280,720)})
        {
            Loc.Language=lang; GetTree().Root.Size=new(width,height); game.Call("RefreshLocalisedText");
            game.Call("RefreshSituationRoom",true); await Wait(.4);
            var fp=CampaignFingerprint.Of(world);
            // Step 4 of the interface plan: the hints are a list of words under the date plate,
            // placed by hud.alerts; the first row is "Next", the rest carry a severity dot.
            var list=game.FindChild("CampaignAlerts",true,false) as Control;
            var next=game.FindChild("CampaignAlertNext",true,false) as CampaignHintButton;
            var rows=list.FindChildren("CampaignAlertRow_*","Button",true,false).OfType<CampaignHintButton>().Where(b=>b.Visible).ToArray();
            Check(list is not null && list.HasMeta("skin_layout") && list.GetMeta("skin_layout").AsString()=="hud.alerts",
                "the alert list is placed by its layout key hud.alerts: "+lang+width);
            Check(list.IsVisibleInTree() && next is { Visible:true } && next.GetIndex()==0 && next.Text.Length>0,
                "the alert list is on screen and \"Next\" is its first row: "+lang+width);
            Check(rows.Length>0 && rows.Length<=(int)Ui.Metric("hud.alerts.max_rows",6) && rows.All(b=>b.Glyph is not null && b.Dot.A>0),
                "every row has its glyph and severity dot, and no more rows than hud.alerts.max_rows: "+lang+width);
            Check(new[]{ next }.Concat(rows).All(b=>b.Glyph is null || new Rect2(Vector2.Zero,b.Size).Grow(.5f).Encloses(b.GlyphRect)),
                "every row's glyph sits inside its row");
            Check(new[]{ next }.Concat(rows).All(b=>b.GetGlobalRect().Size.Y>=22 && b.Text.Length>0),
                "rows are captioned and tall enough to hit");
            var plate=game.FindChild("DatePlate",true,false) as Control;
            var report=game.FindChild("StrategicOutliner",true,false) as Control;
            Check(plate is not null && list.GetGlobalRect().Position.Y>=plate.GetGlobalRect().End.Y-.5f,"the list starts under the date plate");
            Check(report is not { Visible:true } || !report.GetGlobalRect().Intersects(list.GetGlobalRect()),"the situation report docks under the list");
            if (report is { Visible: true } && game.FindChild("MapControls", true, false) is Control { Visible: true } bar)
            {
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
            Check(list.GetGlobalRect().End.X<=game.Size.X && list.GetGlobalRect().Position.Y>0,"alert list fits viewport");
            Check(game.FindChild("HintClusterMust",true,false) is null && game.FindChild("CampaignBrief",true,false) is null,
                "the old strip of pictures and the blue Next bar are gone");
            Check(rows.Where(b=>!b.Name.ToString().StartsWith("CampaignAlertRow_world_")).All(b=>!string.IsNullOrEmpty(b.TooltipText) &&
                b.TooltipText.Contains(Loc.Get("Left-click: open. Right-click: hide temporarily (urgent hints return tomorrow)."))),"all hint rows explain both mouse buttons");
            Check(new[] { "must", "should", "could", "important", "treasury", "good_food", "materials", "good_energy",
                "good_ammunition", "good_copper", "good_lithium", "good_sulfur", "research", "elections", "decision", "personnel",
                "alert_construction", "alert_supply", "diplomacy", "organisations", "wars", "alert_battle", "unrest", "alert_event" }
                .All(key => CampaignHintArt.Of(key) is AtlasTexture { Region.Size.X: > 0, Region.Size.Y: > 0 }),
                "all 24 generated symbols have nonempty cropped atlas regions");
            await Capture("alert-list-"+lang+"-"+width);
            var hovered=rows.First();
            GetViewport().NotifyMouseExited(); GetViewport().NotifyMouseEntered();
            // The responsive HUD lives in a scaled CanvasLayer. GlobalRect is in
            // canvas coordinates; input belongs to the viewport, including that scale.
            var mousePoint=hovered.GetGlobalTransformWithCanvas()*(hovered.Size*.5f);
            GetViewport().PushInput(new InputEventMouseMotion { Position=mousePoint },true); await Wait(.9);
            Check(GetViewport().GuiGetHoveredControl()==hovered,"real viewport mouse motion reaches an alert row");
            await Capture("alert-hover-"+lang+"-"+width);
            GetViewport().PushInput(new InputEventMouseMotion { Position=new Vector2(300,300) },true);
            game.Call("ToggleCampaignAlertList");
            await Wait(.2);
            var popup=game.FindChild("CampaignAlertPopup",true,false) as Control;
            Check(popup is { Visible:true } && !popup.GetGlobalRect().Intersects(list.GetGlobalRect()),"the full list opens beside the short one");
            await Capture("alerts-expanded-"+lang+"-"+width);
            Check(CampaignFingerprint.Of(world)==fp,"opening the alert list is read-only");
            game.Call("ToggleCampaignAlertList");
        }
        game.Call("ToggleCampaignAlertList"); await Wait(.2);
        var hint=game.FindChild("CampaignHint_shortage_Food",true,false) as Button;
        Check(hint is { Visible:true },"precise food warning is on the alert list");
        var fingerprint=CampaignFingerprint.Of(world);
        hint?.EmitSignal(Control.SignalName.GuiInput,new InputEventMouseButton { ButtonIndex=MouseButton.Right,Pressed=true });
        Check(hint is { Visible:false } && CampaignFingerprint.Of(world)==fingerprint,"actual RMB hides hint without changing campaign");
        (game.FindChild("RestoreCampaignAlerts",true,false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
        Check(hint is { Visible:true },"hidden hint can be restored immediately");
        hint?.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.3);
        Check(game.FindChild("MarketSearch",true,false) is LineEdit search && search.Text==Loc.Get(CommodityCatalog.Get(Commodity.Food).Name),"actual LMB opens responsible commodity market");
        Check(CampaignFingerprint.Of(world)==fingerprint,"hint navigation does not execute a policy or offer");
        game.Call("CloseSidePanel");
        game.Call("EnsureMapSelectionPanels");
        typeof(DealOrForceGame).GetField("_selectedNation",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(game,n);
        typeof(DealOrForceGame).GetField("_countryDossierTab",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(game,"Government");
        typeof(DealOrForceGame).GetField("_mapSelectionNation",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(game,n);
        typeof(DealOrForceGame).GetField("_mapSelectionOpen",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(game,true);
        game.Call("ShowMapSelectionContent");
        var research=game.FindChild("StaffPortfolio_research",true,false) as CheckButton;
        Check(research is not null,"country government card exposes research delegation");
        if (research is not null)
        {
            research.EmitSignal(BaseButton.SignalName.Toggled,false);
            Check(!Delegation.Holds(n,Delegation.Research),"actual staff switch revokes automatic research selection");
        }
        Check(world.IsPaused,"verification campaign remains paused");
        await VerifyDiplomaticMissionInterface(game);
    }

    private async Task VerifyDiplomaticMissionInterface(DealOrForceGame game)
    {
        var world=game.VerificationWorld; var player=world.Player; var target=world.NationByTag("DEU");
        var relation=CampaignDiplomacy.Get(world,player.Id,target.Id);
        player.PoliticalPoints=100; relation.LastActionDay=-30;
        var window = GetTree().Root;
        if (window.Mode != Window.ModeEnum.Windowed)
        {
            window.Mode = Window.ModeEnum.Windowed;
            await Wait(.15);
        }
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        foreach(var (lang,width,height) in new[]{("english",1920,1080),("russian",1920,1080),("russian",1280,720),("english",1280,720)})
        {
            game.Call("CloseDiplomacyScreen");
            window.Size = new(width, height);
            Loc.Language = lang;
            game.Call("RefreshLocalisedText");
            await Wait(.25);
            Check(window.Size.X == width, $"mission window {lang} requested {width} got {window.Size}");
            game.VerificationOpenDiplomacy(target.Tag);
            await Wait(.45);
            var viewport = game.GetViewport();
            viewport.NotifyMouseExited();
            viewport.NotifyMouseEntered();
            // The list intentionally defers action labels until the player opens Actions.
            if (game.FindChild("DiplomacyMobilePaneActions", true, false) is Button tab && tab.IsVisibleInTree())
            {
                await PressRosterTarget(tab, "DiplomacyMobilePaneActions", touch);
                await Wait(.28);
            }
            var button = game.FindChild("DiplomaticMissionOrder", true, false) as Button;
            var partner = game.FindChild("DiplomacyActionTarget", true, false) as Label;
            Check(button is { Disabled: false } && button.IsVisibleInTree() && partner?.Text == target.DisplayName,
                "diplomatic mission has a usable real action: "+lang+width);
            if (button is null || !button.IsVisibleInTree() || button.Disabled || partner?.Text != target.DisplayName) return;
            string weekly = "1.5".Replace('.', Loc.Culture.NumberFormat.NumberDecimalSeparator[0]);
            bool Price(string text) => text.Contains("180") && text.Contains(weekly);
            GD.Print($"MISSION_PRICE {lang} {width} touch={touch} expected={weekly} tip={button.TooltipText.Replace('\n', ' ')}");
            Check(Price(button.TooltipText), "diplomacy explains duration and weekly political price in the active locale");
            (game.FindChild("WideDiplomaticActionScroll", true, false) as ScrollContainer)?.EnsureControlVisible(button);
            await Wait(.1);
            var point = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
            viewport.PushInput(new InputEventMouseMotion { Position = point }, true);
            Check(viewport.GuiGetHoveredControl() == button, $"mission tooltip reachable {lang} {width}");
            var at = viewport.GetFinalTransform() * point;
            var credit = player.PoliticalPoints;
            if (touch) Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = at, Pressed = true });
            await Wait(.9);
            if (touch) Check(Price(TooltipKeeper.VisibleTextFor(game)), $"held mission shows its weekly price {lang} {width}");
            await Capture("diplomatic-mission-price-"+lang+"-"+width);
            if (touch)
            {
                Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = at, Pressed = false });
                await Wait(.18);
                TooltipKeeper.DismissFor(game);
                Check(player.PoliticalPoints == credit && DiplomaticOutreach.Of(relation, player.Id) is null,
                    "reading the mission price cannot dispatch the mission");
            }
            viewport.PushInput(new InputEventMouseMotion { Position = new Vector2(300,300) }, true);
        }
        var action = game.FindChild("DiplomaticMissionOrder", true, false) as Button;
        var before=player.PoliticalPoints; var opinion=relation.Opinion;
        await PressRosterTarget(action, "send diplomatic mission", touch); await Wait(.25);
        Check(player.PoliticalPoints==before-world.Defines.DiplomaticMissionPoliticalCost && DiplomaticOutreach.Of(relation,player.Id) is not null,
            "real diplomacy button dispatches and pays for the authoritative mission");
        Check(relation.Opinion==opinion,"real UI does not secretly grant instant goodwill");
        Check(action.Text==Loc.Get("Recall diplomatic mission") && !action.Disabled,"running mission exposes recall instead of a duplicate dispatch");
        await PressRosterTarget(action, "recall diplomatic mission", touch); await Wait(.25);
        Check(DiplomaticOutreach.Of(relation,player.Id) is null && player.PoliticalPoints==before-world.Defines.DiplomaticMissionPoliticalCost,
            "real recall stops the assignment with no refund or duplicate payment");
        relation.LastActionDay=-30;
        game.Call("CloseDiplomacyScreen");
        var feedbackField=typeof(DealOrForceGame).GetField("_diplomacyFeedback",BindingFlags.NonPublic|BindingFlags.Instance)!;
        var oldFeedback=feedbackField.GetValue(game); feedbackField.SetValue(game,null);
        typeof(DealOrForceGame).GetMethod("ShowMapDiplomacyMenu",BindingFlags.NonPublic|BindingFlags.Instance)!
            .Invoke(game,new object[]{target,new Vector2(500,300)});
        var mapAction=game.FindChild("MapDiplomaticMission",true,false) as Button;
        Check(mapAction is { Disabled:false },"floating map diplomacy exposes the same available mission");
        mapAction.EmitSignal(BaseButton.SignalName.Pressed);
        Check(DiplomaticOutreach.Of(relation,player.Id) is not null && mapAction.Text==Loc.Get("Recall diplomatic mission"),
            "map action pays and refreshes to recall without requiring the wide diplomacy screen");
        mapAction.EmitSignal(BaseButton.SignalName.Pressed);
        Check(DiplomaticOutreach.Of(relation,player.Id) is null,"map action can recall the same real mission");
        feedbackField.SetValue(game,oldFeedback);
        game.Call("CloseMapDiplomacyMenu");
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
            var top = (_alertNextLine?.Id == id && _alertNext.IsVisibleInTree()) ||
                (_alertListButtons.TryGetValue(id, out var item) && item.IsVisibleInTree());
            if (top && row.IsVisibleInTree()) duplicates++;
            if (!top && !row.IsVisibleInTree()) missing++;
        }
        return (_reportLinks.Count, duplicates, missing);
    }
}
