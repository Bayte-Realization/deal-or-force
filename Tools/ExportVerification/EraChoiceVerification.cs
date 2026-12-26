using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-build --verify-era-choices-only --verify-build-output <dir>
    // For each phone canvas, set DOF_EMULATE_PHONE=1280x720 or 1560x720 before launching
    // with --rendering-method gl_compatibility. The platform profile is fixed at startup.
    // The scenario gates are tested in --era-choices-only. Here the paused, disposable
    // export world receives those exact cards so the packed art, layout and command run together.
    private async Task VerifyEraChoices(DealOrForceGame game)
    {
        Check(DisplayServer.GetName() != "headless", "era choices need a rendered viewport");
        if (DisplayServer.GetName() == "headless") return;
        var world = game.VerificationWorld;
        var country = world.NationByTag("POL") ?? world.Player;
        CloseTourScreens(game);
        world.ConfigureSinglePlayer(country.Id);
        world.IsPaused = true;
        Delegation.Set(country, Delegation.Cabinet, false);
        var window = GetTree().Root;
        var savedLanguage = Loc.Language;
        var savedSize = window.Size;
        var savedMode = window.Mode;
        var phone = Platform.GodotPlatformBridge.EmulatedPhone;
        var oldText = SettingsCatalog.Chosen(Ui.PhoneTextSetting);
        var samples = new[]
        {
            ("1619", "era_confessional_ploughmen", "ploughmen"),
            ("1854", "era_industrial_valve_drawing", "valve_drawing"),
            ("1986", "era_late_cold_war_last_hour", "last_hour")
        };

        try
        {
            await ConfigureVerificationWindow();
            var sizes = phone ? new[] { Platform.GodotPlatformBridge.EmulatedCanvas } :
                int.TryParse(System.Environment.GetEnvironmentVariable("DOF_ORDER_WIDTH"), out _)
                ? new[] { window.Size } : new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) };
            window.Mode = Window.ModeEnum.Windowed;
            foreach (var size in sizes)
            {
                window.Size = size;
                await Wait(.3);
                Check(window.Size == size, "era choices viewport " + size);
                if (phone)
                    Check(Platform.PlatformProfile.Current?.IsTouchPrimary == true && window.ContentScaleSize == size,
                        "era choices touch profile and canvas " + size);
                foreach (var language in new[] { "english", "russian" })
                {
                    if (phone) SettingsCatalog.Store(Ui.PhoneTextSetting, "0");
                    Loc.Language = language;
                    game.Call("RefreshLocalisedText");
                    game.Call("Refresh");
                    await Wait(.2);
                    for (int i = 0; i < samples.Length; i++)
                    {
                        var (year, id, art) = samples[i];
                        var label = $"era-choice-{year}-{language}-{size.X}" + (phone ? "-phone" : "");
                        var card = EventCatalog.Find(id);
                        Check(card is { Options.Length: 3 } && card.Picture == art &&
                            ResourceLoader.Exists(EventPictures.PathFor(card)), label + " shipped card and illustration");
                        if (card is null) return;
                        var pick = (i + (language == "russian" ? 1 : 0) + (size.X <= 1280 ? 2 : 0)) % 3;
                        await VerifyEraChoiceCard(game, country, card, pick, label);
                        if (_failures != 0) return;
                    }
                    if (phone)
                    {
                        SettingsCatalog.Store(Ui.PhoneTextSetting, "18");
                        await Wait(.1);
                        Check(Ui.PhoneTextFloor == 18, "largest phone text setting");
                    }
                    await VerifyLongEraChoice(game, country, EventCatalog.Find(samples[1].Item2),
                        $"era-scroll-{language}-{size.X}" + (phone ? "-phone" : ""));
                    if (_failures != 0) return;
                }
            }
        }
        finally
        {
            if (phone) SettingsCatalog.Store(Ui.PhoneTextSetting, oldText);
            Loc.Language = savedLanguage;
            window.Size = savedSize;
            window.Mode = savedMode;
        }
    }

    private async Task VerifyEraChoiceCard(DealOrForceGame game, Nation nation, CampaignEventDefinition card,
        int pick, string label)
    {
        var world = game.VerificationWorld;
        world.PendingEvents.RemoveAll(p => p.NationId == nation.Id);
        world.ScheduledEvents.RemoveAll(e => e.NationId == nation.Id && card.Options.Any(o => o.Next == e.EventId));
        nation.EventMemory.Remove(card.Id);
        nation.Treasury = 100;
        nation.WarSupport = nation.StandardOfLiving = nation.Stability = .5f;
        nation.PoliticalPoints = 20;
        var pending = EventSystem.RaiseEraChoice(world, nation, card);
        Check(pending is not null && world.PendingEvents.Contains(pending), label + " queued for a player");
        if (pending is null) return;
        game.Call("RefreshEventInterface");
        await Wait(.25);
        var layer = game.FindChild("CampaignEvent", true, false) as Control;
        var picture = layer?.FindChild("EventPicture", true, false) as TextureRect;
        var scroll = layer?.FindChild("EventChoicesScroll", true, false) as ScrollContainer;
        Check(layer?.IsVisibleInTree() == true && picture?.IsVisibleInTree() == true &&
            scroll?.IsVisibleInTree() == true, label + " visible event, picture and choices");
        if (layer is null || picture is null || scroll is null) return;
        var panel = layer.FindChildren("*", "PanelContainer", true, false).OfType<PanelContainer>()
            .FirstOrDefault(p => p.IsAncestorOf(picture));
        CheckFits(panel, label);
        var titles = layer.FindChildren("*", "Label", true, false).OfType<Label>()
            .Where(l => l.IsVisibleInTree()).Select(l => l.Text).ToArray();
        Check(titles.Contains(Loc.Get(card.Title)) && titles.Contains(Loc.Get(card.Description)),
            label + " translated headline and story");
        var frame = picture.Texture as AtlasTexture;
        Check(frame?.Atlas is not null && frame.Atlas.ResourcePath == EventPictures.PathFor(card) &&
            frame.Region.Size.Y > 0 && frame.Atlas.GetWidth() > 0 &&
            Math.Abs(frame.Region.GetCenter().Y / frame.Atlas.GetHeight() - card.PictureFocusY) < .003f,
            label + " packed texture and focal point");
        var article = layer.FindChild("EventArticleScroll", true, false) as ScrollContainer;
        var deadline = layer.FindChild("EventDeadline", true, false) as Label;
        Check(article is not null && panel is not null &&
            panel.GetGlobalRect().Grow(1).Encloses(article.GetGlobalRect()) &&
            panel.GetGlobalRect().Grow(1).Encloses(scroll.GetGlobalRect()) &&
            !article.GetGlobalRect().Intersects(scroll.GetGlobalRect()), label + " independent article and answers");
        Check(deadline is { Visible: true } && deadline.Text == Loc.Format("event.read.deadline", card.DecisionDays),
            label + " current decision deadline");
        var before = CampaignFingerprint.Of(world);
        await Capture(label);
        var artButton = layer.FindChild("EventShowArt", true, false) as Button;
        var full = layer.FindChild("EventFullArt", true, false) as TextureRect;
        Check(artButton?.IsVisibleInTree() == true && full is not null, label + " art control");
        if (artButton is null || full is null) return;
        PressEventControl(game, artButton);
        await Wait(.12);
        Check(full.IsVisibleInTree() && !scroll.IsVisibleInTree() &&
            full.StretchMode == TextureRect.StretchModeEnum.KeepAspectCentered &&
            full.Texture?.ResourcePath == EventPictures.PathFor(card) && artButton.Text == Loc.Get("event.read.back"),
            label + " full illustration and a visible way back");
        CheckFits(full, label + " full illustration");
        if (pick == 2) await Capture(label + "-art");
        PressEventControl(game, artButton);
        await Wait(.12);
        Check(scroll.IsVisibleInTree() && !full.Visible && world.PendingEvents.Contains(pending),
            label + " art preview did not consume an answer");
        var buttons = Enumerable.Range(0, card.Options.Length)
            .Select(i => layer.FindChild("EventChoice" + i, true, false) as Button).ToArray();
        for (int i = 0; i < buttons.Length; i++)
        {
            var button = buttons[i];
            var option = card.Options[i];
            Check(button is { Disabled: false } && button.IsVisibleInTree() && button.Text == Loc.Get(option.Title) &&
                button.FindChildren("*", "Label", true, false).OfType<Label>()
                    .Any(l => l.Text.Contains(option.NextDays.ToString(), StringComparison.Ordinal)),
                label + " translated answer and delay " + i);
            if (button is null) return;
            var heading = button.FindChild("EventAnswer", true, false) as Label;
            var prose = button.FindChild("EventConsequence", true, false) as Label;
            var cost = button.FindChild("EventCost", true, false) as Label;
            Check(heading?.Text == Loc.Get(option.Title) && prose?.Text == Loc.Get(option.Consequence) &&
                cost is not null && cost.Text.Contains(ScriptedEffects.InlineSummary(world, nation, option.Effect)) &&
                button.AccessibilityName.Contains(cost.Text), label + " visible and accessible consequence " + i);
            if (heading is null || prose is null || cost is null) return;
            var floor = Platform.GodotPlatformBridge.EmulatedPhone ? 16f : 14f;
            var lines = new[] { heading, prose, cost };
            Check(lines.All(l => l.GetThemeFontSize("font_size") * Ui.PixelScale(l) >= floor - .1f &&
                    !l.ClipText && l.GetLineCount() <= l.GetVisibleLineCount() &&
                    button.GetGlobalRect().Grow(1).Encloses(l.GetGlobalRect())),
                label + $" readable wrapped labels {i}, cost px={cost.GetThemeFontSize("font_size") * Ui.PixelScale(cost):F1}");
            button.GrabFocus();
            await Wait(.05);
            Check(button.HasFocus() && scroll.GetGlobalRect().Grow(1).Encloses(button.GetGlobalRect()) &&
                GetTree().Root.GetVisibleRect().HasPoint(button.GetGlobalRect().GetCenter()),
                label + " keyboard focus reaches answer " + i);
        }
        var target = buttons[pick];
        scroll.EnsureControlVisible(target);
        await Wait(.1);
        Check(CampaignFingerprint.Of(world) == before, label + " reading and scrolling do not change the world");
        PressEventControl(game, target);
        await Wait(.2);
        var selected = card.Options[pick];
        var scheduled = world.ScheduledEvents.Where(s => s.NationId == nation.Id &&
            card.Options.Any(o => o.Next == s.EventId)).ToArray();
        Check(!world.PendingEvents.Contains(pending) && !layer.IsVisibleInTree() && scheduled.Length == 1 &&
            scheduled[0].EventId == selected.Next && scheduled[0].Day == world.ElapsedDays + selected.NextDays,
            label + " click scheduled only the selected branch " + pick);
        var line = world.Chronicle.Read(nation.Id, nation.Id, false).FirstOrDefault(e => e.Kind == "era_choice");
        Check(line is { Public: false } && line.Subject == card.Title && line.Place == selected.Title &&
            NewsFeed.TextFor(world, line).Contains(Loc.Get(selected.Title)), label + " translated private answer");
    }

    // Viewport.PushInput supplies individual events. Pair the touch contact with
    // the mouse events Godot normally synthesizes for a standard Button.
    private static void PressEventControl(DealOrForceGame game, Control target, float swipe = 0)
    {
        var viewport = game.GetViewport();
        bool touch = Platform.GodotPlatformBridge.EmulatedPhone;
        var point = target.GetGlobalTransformWithCanvas() * (target.Size * .5f);
        if (touch) viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = point, Pressed = true }, true);
        viewport.PushInput(new InputEventMouseButton { Device = touch ? -1 : 0, Position = point, GlobalPosition = point,
            ButtonIndex = MouseButton.Left, ButtonMask = MouseButtonMask.Left, Pressed = true }, true);
        if (touch && swipe != 0)
        {
            var step = new Vector2(0, swipe / 6f);
            for (int i = 0; i < 6; i++)
            {
                point += step;
                viewport.PushInput(new InputEventScreenDrag { Index = 0, Position = point, Relative = step }, true);
            }
        }
        if (touch) viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = point, Pressed = false }, true);
        viewport.PushInput(new InputEventMouseButton { Device = touch ? -1 : 0, Position = point, GlobalPosition = point,
            ButtonIndex = MouseButton.Left, Pressed = false }, true);
    }

    private async Task VerifyLongEraChoice(DealOrForceGame game, Nation nation, CampaignEventDefinition source,
        string label)
    {
        // A mod can put more than three answers on the desk. Use the actual localized
        // choices in a disposable long card, without touching the catalogue.
        var world = game.VerificationWorld;
        var fixture = new CampaignEventDefinition
        {
            Id = "qa_long_era_choice", Title = source.Title,
            Description = string.Join("\n\n", Enumerable.Repeat(Loc.Get(source.Description), 5)),
            Options = source.Options.Concat(source.Options).Concat(source.Options).ToArray()
        };
        world.ScheduledEvents.RemoveAll(e => e.NationId == nation.Id && source.Options.Any(o => o.Next == e.EventId));
        var pending = EventSystem.RaiseDefinition(world, nation.Id, fixture);
        game.Call("RefreshEventInterface");
        await Wait(.3);
        var layer = game.FindChild("CampaignEvent", true, false) as Control;
        var scroll = layer?.FindChild("EventChoicesScroll", true, false) as ScrollContainer;
        var article = layer?.FindChild("EventArticleScroll", true, false) as ScrollContainer;
        var down = layer?.FindChild("EventPageDown", true, false) as Button;
        var up = layer?.FindChild("EventPageUp", true, false) as Button;
        var first = layer?.FindChild("EventChoice0", true, false) as Button;
        var last = layer?.FindChild("EventChoice8", true, false) as Button;
        Check(pending is not null && scroll is not null && article is not null && down?.IsVisibleInTree() == true &&
            up?.IsVisibleInTree() == true && first is not null && last is not null, label + " long card and paging controls");
        if (pending is null || scroll is null || article is null || down is null || up is null ||
            first is null || last is null) return;
        var before = CampaignFingerprint.Of(world);
        var bar = scroll.GetVScrollBar();
        Check(scroll.ScrollVertical == 0 && bar.Page > 0 && bar.MaxValue > bar.Page &&
            up.Disabled && !down.Disabled, label + " starts on the first answer");
        await Capture(label + "-top");
        if (Platform.GodotPlatformBridge.EmulatedPhone)
        {
            var camera = game.VerificationCameraTarget;
            PressEventControl(game, first, -Math.Min(125, first.Size.Y * .7f));
            await Wait(.32);
            Check(scroll.ScrollVertical > 0 && world.PendingEvents.Contains(pending) && article.ScrollVertical == 0,
                label + " swipe starting on a button scrolls without making a decision");
            if (!world.PendingEvents.Contains(pending)) return;
            PressEventControl(game, article, -140);
            await Wait(.32);
            Check(article.ScrollVertical > 0 && SameView(camera, game.VerificationCameraTarget),
                label + " article swipe keeps the map still");
        }
        else
        {
            last.GrabFocus();
            await Wait(.1);
            Check(scroll.ScrollVertical > 0 && scroll.GetGlobalRect().Grow(1).Encloses(last.GetGlobalRect()),
                label + " keyboard focus reaches the last answer");
        }
        for (int i = 0; i < 12 && !up.Disabled; i++) { PressEventControl(game, up); await Wait(.08); }
        Check(scroll.ScrollVertical == 0 && up.Disabled, label + " return to the first answer");
        for (int i = 0; i < 12 && !down.Disabled; i++) { PressEventControl(game, down); await Wait(.08); }
        await Capture(label + "-bottom");
        Check(down.Disabled && scroll.GetGlobalRect().Grow(1).Encloses(last.GetGlobalRect()) &&
            CampaignFingerprint.Of(world) == before, label + " paging reaches the last answer without spending");
        PressEventControl(game, last);
        await Wait(.2);
        Check(!world.PendingEvents.Contains(pending) && world.ScheduledEvents.Count(e =>
            e.NationId == nation.Id && e.EventId == source.Options.Last().Next) == 1,
            label + " last answer submitted exactly once");
    }
}
