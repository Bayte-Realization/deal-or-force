using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-clock-dispatch-only. Feed the production clock and journal
    // recorded events in an isolated campaign, without starting an actual war.
    private async Task VerifyClockDispatch(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Clock dispatch needs isolated documents.");
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        var world = game.VerificationWorld;
        game.VerificationPause();
        var player = world.NationByTag("POL");
        var other = world.Nations.Where(n => n.Id != player.Id && !n.Landless && n.Population > 0)
            .OrderByDescending(n => n.Gdp).Take(5).ToArray();
        world.AccessGate.EnterWrite();
        try { world.FinishStep(); world.ConfigureSinglePlayer(player.Id); }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        SettingsCatalog.Store("ui_shell", "new");
        SettingsCatalog.Store(ShellMessages.PresetSetting, "calm");
        SettingsCatalog.Store(HeadlinePopups.Setting, "all");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.5);
        var touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        var view = game.GetViewport();
        Control Find(string name) => game.FindChild(name, true, false) as Control;
        bool Shown(string name) => Find(name)?.IsVisibleInTree() == true;
        Task<bool> Press(string name) => ClickCampaignIdentity(Find(name) as Button, name);
        const string pause = "ShellDatePauseButton", close = "CloseShellNewsModal", jump = "ShellClockCause";
        var open = touch ? "ShellBriefingNews" : "ShellWorldDefconButton";
        var state = (Label)Find("ShellClockState");
        var cue = (Label)Find("ShellClockCue");
        bool Paused() => state.Text == Loc.Format("hud.clock.paused", game.VerificationClockSpeed);
        bool Fits(Label label) => label.GetVisibleLineCount() > 0 &&
            label.GetThemeFont("font").GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size")).X <= label.Size.X + 1;
        long Record(Nation actor, Nation target, bool secret = false)
        {
            world.AccessGate.EnterWrite();
            try
            {
                world.Chronicle.Record(world, secret ? "covert_coup_done" : "war_started", actor.Id, target.Id, isPublic: !secret);
                return world.Chronicle.Entries[^1].Sequence;
            }
            finally { world.AccessGate.ExitWrite(); }
        }
        void Tap(Control control, float fraction)
        {
            var point = control.GetGlobalTransformWithCanvas() * (control.Size * new Vector2(fraction, .5f));
            view.PushInput(new InputEventMouseMotion { Position = point }, true);
            view.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left, Pressed = true,
                ButtonMask = MouseButtonMask.Left }, true);
            view.PushInput(new InputEventMouseButton { Position = point, ButtonIndex = MouseButton.Left }, true);
        }

        Check(Paused() && !cue.Visible && Shown(open), "manual pause has no invented cause");
        if (touch)
        {
            var speed = game.VerificationClockSpeed == 2 ? 3 : 2;
            var well = Find("ShellSpeedWell");
            var point = view.GetFinalTransform() * (well.GetGlobalTransformWithCanvas() * (well.Size * new Vector2((speed - .5f) / 8f, .5f)));
            Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = point, Pressed = true });
            await Wait(.06);
            Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = point, Pressed = false });
            await Wait(.2);
            Check(Paused() && game.VerificationClockSpeed == speed && cue.IsVisibleInTree() &&
                cue.Text == Loc.Get("clock.dispatch.ready") && Fits(cue), "speed selection alone does not run the clock");
            await Capture("dispatch-speed");
        }
        var hidden = Record(other[0], player, secret: true);
        var mine = Record(player, other[1], secret: true);
        var pins = Enumerable.Range(1, 3).Select(i => Record(other[i], other[i + 1])).ToArray();
        await Wait(.35);
        var paper = Find("ShellNewspaperCard");
        if (Shown("ShellNewspaperCard")) Tap(paper, .35f);
        await Wait(.15);
        var clipping = paper.AccessibilityName;
        bool IsPinned() => paper.FindChildren("*", "Label", true, false).OfType<Label>()
            .Any(l => l.IsVisibleInTree() && l.Text == Loc.Get("shell.pinned"));
        Check(IsPinned(), "a world story is pinned on the map");
        if (!await Press(open)) return;
        Check(!Shown("ShellDispatch_" + hidden) && Shown("ShellDispatch_" + mine) && !Shown(jump),
            "only the acting country sees its private result");
        if (touch)
        {
            var policy = (Label)Find("ShellDispatchPolicy");
            var speed = game.VerificationClockSpeed;
            bool Shows(string key) => Paused() && Fits(policy) && policy.Text == Loc.Get("clock.dispatch." + key);
            Check(Shows("ours"), "calm shows its direct declaration rule");
            if (!await Press("ShellPreset_focus")) return;
            Check(Shows("any"), "focus shows the wider pause rule");
            if (!await Press("ShellPreset_dispatch")) return;
            Check(Shows("none"), "dispatch shows normal speed behavior");
            Tap(Find("ShellSpeedWell"), .97f);
            await Wait(.15);
            Check(game.VerificationClockSpeed == 8 && Shows("ours"), "dispatch updates its warning at speed eight");
            Tap(Find("ShellSpeedWell"), (speed - .5f) / 8f);
            if (!await Press("ShellPreset_calm")) return;
        }
        foreach (var seq in pins)
            if (!await Press("ShellDispatchPin_" + seq)) return;
        if (!await Press(close) || !await Press(pause)) return;
        Check(!Paused() && !cue.Visible, "tapping the date resumes at the selected speed");
        Record(other[0], other[1]);
        await Wait(.25);
        Check(!Paused() && !cue.Visible, "a distant declaration leaves the calm clock running");
        var cause = Record(other[0], player);
        await Wait(.45);
        var expected = Loc.Format("clock.dispatch.reason", Loc.Get("clock.dispatch.defending"));
        Check(Paused() && (!touch || cue.Visible && cue.Text == expected && Fits(cue) &&
            Fits((Label)Find("ShellClockDate")) && Fits(state)), "automatic pause shows the real event and keeps the date readable");
        Check(IsPinned() && paper.AccessibilityName == clipping, "automatic pause leaves the pinned story in place");
        await Capture("dispatch-paused");
        if (!await Press(open)) return;
        var rows = Find("ShellDispatchRows");
        var modal = Find("ShellRecentNewsModal");
        var card = Find("ShellDispatch_" + cause);
        Check(Shown(jump) && card is not null && rows.GetChild(0).Name == "ShellDispatch_" + pins[^1] &&
            rows.GetChildren().Count(c => c.Name == "ShellDispatch_" + cause) == 1, "the reason appears once behind manual pins");
        Check(view.GetVisibleRect().Grow(1).Encloses(modal.GetGlobalRect()) &&
            !modal.GetGlobalRect().Intersects(Find("ShellDatePlate").GetGlobalRect()), "journal stays clear of the date control");
        Check(!modal.GetGlobalRect().Intersects(paper.GetGlobalRect()) && IsPinned(), "the journal leaves the entire pinned story readable");
        if (!await Press(jump) || card is null) return;
        var scroll = (ScrollContainer)Find("ShellDispatchScroll");
        Check(scroll.GetGlobalRect().Grow(1).Encloses(card.GetGlobalRect()) &&
            card.FindChild("ShellDispatchStopped", true, false) is Label { Visible: true }, "the pause link reveals the matching story");
        var stamp = (Label)card.FindChild("ShellDispatchDate", true, false);
        Check(Fits(stamp) && stamp.Text == world.DisplayDate(), "the journal prints the current campaign date in the selected language");
        if (touch) Check(Enumerable.Range(0, 4).Select(n => Find("ShellDispatchTab_" + n)).OfType<Button>()
            .Where(b => b.IsVisibleInTree()).All(b => b.Size.Y >= 44 &&
                b.GetThemeFont("font").GetStringSize(b.Text, fontSize: b.GetThemeFontSize("font_size")).X <=
                b.Size.X - b.GetThemeStylebox("normal").GetMinimumSize().X + 1), "touch journal tabs fit without truncation");
        await Capture("dispatch-journal");
        if (!await Press(pause)) return;
        Check(!Paused() && !cue.Visible && !Shown(jump), "resuming clears the stop reason without changing pins");
        if (!await Press(pause)) return;
        Record(other[2], player);
        await Wait(.25);
        Check(Paused() && !cue.Visible && !Shown(jump), "a new declaration while manually paused does not claim credit");
        game.VerificationOrderObserver(true);
        await Wait(.4);
        if (!Shown("ShellRecentNewsModal") && !await Press("ShellWorldDefconButton")) return;
        Check(!Shown("ShellDispatch_" + mine) && !Shown("ShellDispatch_" + hidden) && !Shown(jump) && !cue.Visible,
            "switching to observer clears the last reader's private rows and cause");
    }
}
