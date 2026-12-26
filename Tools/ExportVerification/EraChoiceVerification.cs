using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-build --verify-era-choices-only --verify-build-output <dir>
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
        var samples = new[]
        {
            ("1619", "era_confessional_ploughmen", "ploughmen"),
            ("1854", "era_industrial_valve_drawing", "valve_drawing"),
            ("1986", "era_late_cold_war_last_hour", "last_hour")
        };

        try
        {
            await ConfigureVerificationWindow();
            var sizes = int.TryParse(System.Environment.GetEnvironmentVariable("DOF_ORDER_WIDTH"), out _)
                ? new[] { window.Size } : new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) };
            window.Mode = Window.ModeEnum.Windowed;
            foreach (var size in sizes)
            {
                window.Size = size;
                await Wait(.3);
                Check(window.Size == size, "era choices viewport " + size);
                foreach (var language in new[] { "english", "russian" })
                {
                    Loc.Language = language;
                    game.Call("RefreshLocalisedText");
                    game.Call("Refresh");
                    await Wait(.2);
                    for (int i = 0; i < samples.Length; i++)
                    {
                        var (year, id, art) = samples[i];
                        var label = $"era-choice-{year}-{language}-{size.X}";
                        var card = EventCatalog.Find(id);
                        Check(card is { Options.Length: 3 } && card.Picture == art &&
                            ResourceLoader.Exists(EventPictures.PathFor(card)), label + " shipped card and illustration");
                        if (card is null) return;
                        var pick = (i + (language == "russian" ? 1 : 0) + (size.X <= 1280 ? 2 : 0)) % 3;
                        await VerifyEraChoiceCard(game, country, card, pick, label);
                        if (_failures != 0) return;
                    }
                }
            }
        }
        finally
        {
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
        Check(picture.GetGlobalRect().End.Y <= scroll.GetGlobalRect().Position.Y + 1,
            label + " picture leaves the choices clear");
        var before = CampaignFingerprint.Of(world);
        await Capture(label);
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
            scroll.EnsureControlVisible(button);
            await Wait(.05);
            Check(scroll.GetGlobalRect().Grow(1).HasPoint(button.GetGlobalRect().GetCenter()) &&
                GetTree().Root.GetVisibleRect().HasPoint(button.GetGlobalRect().GetCenter()),
                label + " reachable answer " + i);
        }
        var target = buttons[pick];
        scroll.EnsureControlVisible(target);
        await Wait(.1);
        Check(CampaignFingerprint.Of(world) == before, label + " reading and scrolling do not change the world");
        var point = target.GetGlobalTransformWithCanvas() * (target.Size * .5f);
        var viewport = game.GetViewport();
        viewport.PushInput(new InputEventMouseButton { Position = point, GlobalPosition = point,
            ButtonIndex = MouseButton.Left, ButtonMask = MouseButtonMask.Left, Pressed = true }, true);
        viewport.PushInput(new InputEventMouseButton { Position = point, GlobalPosition = point,
            ButtonIndex = MouseButton.Left, Pressed = false }, true);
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
}
