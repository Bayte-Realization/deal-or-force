using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // --verify-army-workspace-only. Reproduce the reported switches between a
    // 93-division doctrine page and a 106-division orders panel with real units.
    private async Task VerifyArmyWorkspace(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Army workspace needs isolated documents.");
        await ConfigureVerificationWindow();
        if (System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") is "english" or "russian")
        {
            Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
            game.Call("RefreshLocalisedText");
        }
        var shell = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic" ? "classic" : "new";
        var world = game.VerificationWorld;
        game.VerificationPause();
        world.AccessGate.EnterWrite();
        try { world.FinishStep(); world.ConfigureSinglePlayer(world.NationByTag("CHN").Id); }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationResetArmyOrdersPanel();
        game.VerificationSelectPlayerCountry();
        SettingsCatalog.Store("ui_shell", shell);
        game.Call("ApplySetting", "ui_shell");
        await Wait(.4);
        var touch = PlatformProfile.Current?.IsTouchPrimary == true;
        var viewport = game.GetViewport();
        var units = world.Armies.Where(a => ArmyInteraction.CanSelect(world, a) && a.Personnel > 0)
            .OrderBy(a => a.Id).Take(106).ToArray();
        var expected = CampaignFingerprint.Of(world);
        Control Find(string name) => game.FindChild(name, true, false) as Control;
        Button Btn(string name) => Find(name) as Button;
        var panel = Find("ArmyWorkspace");
        var list = game.VerificationRosterScroll;
        var tabs = Find("ArmyCommandTabs") as TabContainer;
        var frame = Find("ArmyRosterFrame");
        var header = Find("ArmyCommandBanner");
        var sections = Find("ArmySections");
        bool ready = units.Length == 106 && list is not null && tabs is not null && header is not null &&
            panel is not null && frame is not null && sections is not null && game.IsNewShellActive == (shell == "new");
        Check(ready, $"army workspace loaded shell={shell} canvas={viewport.GetVisibleRect().Size} touch={touch} language={Loc.Language}");
        if (!ready) return;
        var sortedNames = new[] { "106. Unit", "2. Unit", "10. Unit", "1. Unit", "02. Unit", "2. Unit 10", "2. Unit 3" }
            .OrderBy(x => x, ArmyRosterNames.Instance);
        Check(sortedNames.SequenceEqual(new[] { "1. Unit", "2. Unit", "02. Unit", "2. Unit 3", "2. Unit 10", "10. Unit", "106. Unit" }) &&
            ArmyRosterNames.Instance.Compare("HQ 92233720368547758080", "HQ 100000000000000000000") < 0,
            "numeric runs use magnitude and stable leading-zero ties without integer overflow");
        async Task Press(Button button, string name)
        {
            if (touch) await PressRosterTarget(button, name, true);
            else await ClickCampaignIdentity(button, name);
            await Wait(.13);
        }
        async Task Pick(Army[] selected)
        {
            game.VerificationPickOrderUnits(selected);
            await Wait(.22);
            if (!game.VerificationOrderRosterShown) await Press(Btn("ArmyStripRoster"), "show roster");
            Check(game.VerificationPickedArmies(selected) && game.VerificationArmyOrdersVisible,
                "new selection opens the roster and its orders, count=" + selected.Length);
        }
        void CheckList(Army[] selected, string stage, int minimum)
        {
            var displayed = selected.Select(a => game.VerificationRosterButton(a.Id))
                .Where(b => b is not null && b.IsVisibleInTree() && list.GetGlobalRect().Encloses(b.GetGlobalRect())).ToArray();
            GD.Print($"ARMY_WORKSPACE {stage} count={selected.Length} visible={displayed.Length} " +
                $"panel={panel.GetGlobalRect()} header={header.GetGlobalRect()} list={list.GetGlobalRect()} " +
                $"deck={tabs.GetGlobalRect()} page={tabs.CurrentTab} scroll={list.ScrollVertical}");
            CheckFits(panel, stage);
            Check(list.IsVisibleInTree() && frame.IsVisibleInTree() && displayed.Length >= minimum &&
                displayed.All(b => !b.Disabled && b.Size.Y >= (touch ? 44 : 30)),
                $"{stage} at least {minimum} whole, selectable rows, got {displayed.Length}");
            Check(!list.GetGlobalRect().Intersects(tabs.GetGlobalRect()) &&
                panel.GetGlobalRect().Grow(1).Encloses(tabs.GetGlobalRect()) && header.Size.Y <= 68,
                stage + " compact header and disjoint roster and actions");
            if (header.IsVisibleInTree())
            {
                foreach (var id in new[] { "ArmySelectionTitle", "ArmySelectionCount" })
                    Check(Find(id) is Label label && label.Text.Length > 0 &&
                        label.GetThemeFont("font").GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size")).X <= label.Size.X + 1,
                        stage + " common selection label fits " + id);
            }
            Check(game.VerificationOrderSelection(selected) && world.IsPaused &&
                game.VerificationGlobe.VerificationArmyIdsMatch(selected.Select(a => a.Id)),
                stage + " roster and map recipients agree");
        }
        void CheckButton(string id)
        {
            var b = Btn(id);
            Check(b is not null && b.IsVisibleInTree() && b.Size.Y >= (touch ? 44 : 30) &&
                panel.GetGlobalRect().Grow(1).Encloses(b.GetGlobalRect()) &&
                b.GetThemeFont("font").GetStringSize(b.Text, fontSize: b.GetThemeFontSize("font_size")).X
                    <= b.Size.X - b.GetThemeStylebox("normal").GetMinimumSize().X + 1,
                $"full action {id} text={b?.Text} bounds={b?.GetGlobalRect()}");
        }

        var small = units.Take(14).ToArray();
        await Pick(small);
        int many = panel.Size.Y >= 700 ? 12 : touch ? 6 : 7;
        CheckList(small, "fourteen", many);
        foreach (var id in new[] { "ArmyPageRoster", "ArmyPageOrders", "ArmyPageStance", "ArmyPageHQ",
            "ArmyPageDoctrines", "ArmyChooseSeveral" })
            CheckButton(id);
        Check(!game.VerificationArmyBookPrepared, "the doctrine book is lazy");
        await Capture("army-workspace-roster");
        await Press(Btn("ArmyChooseSeveral"), "begin choosing");
        CheckList(small, "draft", panel.Size.Y >= 700 ? 13 : 8);
        CheckButton("ArmyChooseApply");
        CheckButton("ArmyChooseCancel");
        await Capture("army-workspace-draft");
        var first = small.OrderBy(a => a.Name, ArmyRosterNames.Instance).First();
        var last = small.OrderBy(a => a.Name, ArmyRosterNames.Instance).Last();
        if (touch)
        {
            var row = game.VerificationRosterButton(first.Id);
            var start = row.GetGlobalTransformWithCanvas() * (row.Size * .5f);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = start, Pressed = true }, true);
            var step = new Vector2(0, -16);
            for (int i = 1; i <= 6; i++)
                viewport.PushInput(new InputEventScreenDrag { Index = 0, Position = start + step * i, Relative = step }, true);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = start + step * 6 }, true);
            await Wait(.25);
            Check(list.ScrollVertical > 0 && Btn("ArmyChooseApply").Disabled && game.VerificationOrderSelection(small),
                "a swipe from a row scrolls without marking or ordering it");
        }
        await Press(game.VerificationRosterButton(first.Id), "mark first");
        await Press(game.VerificationRosterButton(last.Id), "mark last");
        Check(!Btn("ArmyChooseApply").Disabled && game.VerificationOrderSelection(small),
            "a draft preserves the real selection until applied");
        await Press(Btn("ArmyChooseApply"), "apply two");
        CheckList(small.Where(a => a == first || a == last).ToArray(), "pair", 2);
        Check(Find("ArmyBriefMen_0") is Label men && men.Text == Loc.Format("Manpower: {0:N0} of {1:N0}", first.Personnel, first.MaxPersonnel) &&
            Find("ArmyBriefActivity_1") is Label activity && activity.Text.Length > 0, "both chosen units have their own activity and live strength");
        await Capture("army-workspace-pair");

        var book = units.Take(93).ToArray();
        await Pick(book);
        var panelWidth = panel.Size.X;
        foreach (var (page, index) in new[] { ("Orders", 0), ("Stance", 1), ("HQ", 2), ("Doctrines", 3) })
        {
            await Press(Btn("ArmyPage" + page), page);
            CheckList(book, page, panel.Size.Y >= 700 ? 7 : 2);
            Check(tabs.CurrentTab == index && tabs.Size.Y >= (panel.Size.Y >= 700 ? 220 : 170),
                page + " gets an independently usable command area");
            Check(panel.Size.X <= panelWidth + 1, $"{page} does not grow the panel into the command dock");
            if (page == "Orders") { CheckButton("ReturnSelectedToHomeland"); CheckButton("WithdrawSelectedDivisions"); }
            if (page == "Doctrines") Check(game.VerificationDoctrineVisible, "93 divisions and live doctrines share the workspace");
            if (page == "Stance") { CheckButton("ArmyStanceCautious"); CheckButton("ArmyPriorityHigh"); }
            if (page == "HQ") { CheckButton("ArmyHQNewGroup"); CheckButton("ArmyHQDisband"); }
            await Capture("army-workspace-" + page.ToLowerInvariant());
        }
        await Pick(units);
        CheckList(units, "106 after doctrine", many);
        Check(game.VerificationRosterButton(units[0].Id)?.GetParent().GetIndex() == 0 &&
            game.VerificationRosterButton(units[1].Id)?.GetParent().GetIndex() == 1,
            "the first two real divisions are neighbours in the rendered roster");
        await Capture("army-workspace-many");
        CheckButton("ArmyRosterNext");
        CheckButton("ArmyRosterPrevious");
        await Press(Btn("ArmyRosterNext"), "next roster page");
        Check(list.ScrollVertical > 0 && game.VerificationOrderSelection(units),
            "page down reveals different divisions without changing the order recipients");
        await Press(Btn("ArmyRosterPrevious"), "previous roster page");
        Check(list.ScrollVertical == 0 && game.VerificationOrderSelection(units),
            "page up returns to the first row");
        await CheckEntireRoster(game, units);
        var tail = units.OrderBy(a => a.Name, ArmyRosterNames.Instance).Last();
        await Press(game.VerificationRosterButton(tail.Id), "last division");
        CheckList(new[] { tail }, "single", 1);
        Check(Find("ArmyDivisionBrief_1")?.IsVisibleInTree() == false &&
            Find("ArmyBriefEquipment_0") is Label equipment && equipment.Text ==
                Loc.Format("Equipment: {0:P0} · experience: {1:P0}", tail.Equipment, tail.Experience),
            "single selection replaces previous equipment and hides its former neighbour");
        await Capture("army-workspace-single");
        game.VerificationResetArmyOrdersPanel();
        game.VerificationOpenArmyDoctrines();
        await Wait(.3);
        Check(game.VerificationDoctrineVisible && !frame.IsVisibleInTree() && tabs.Size.Y > panel.Size.Y * .65f,
            "without divisions the doctrine page uses the whole panel instead of an empty roster");
        Check(Find("ArmyDoctrineShelfHeading") is Label shelf && shelf.GetLineCount() <= 3,
            "the narrow doctrine shelf count wraps as a sentence");
        await Capture("army-workspace-book");
        Check(world.IsPaused && world.Commands.Count == 0 && CampaignFingerprint.Of(world) == expected,
            "all page, draft and selection changes preserve the campaign");
    }
}
