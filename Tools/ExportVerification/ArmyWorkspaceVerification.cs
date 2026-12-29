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
        var language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE");
        if (!string.IsNullOrEmpty(language))
        {
            Check(Loc.Languages.Contains(language), "requested roster language exists " + language);
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
            Check(Loc.Language == language, "roster uses " + language);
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
        await new ArmyWorkspaceCheck(this, game).Run(shell);
    }

    private sealed class ArmyWorkspaceCheck(ExportVerification probe, DealOrForceGame game)
    {
        private readonly bool touch = PlatformProfile.Current?.IsTouchPrimary == true;
        private readonly Control panel = game.FindChild("ArmyWorkspace", true, false) as Control;
        private readonly ScrollContainer list = game.VerificationRosterScroll;
        private readonly TabContainer tabs = game.FindChild("ArmyCommandTabs", true, false) as TabContainer;
        private readonly Control frame = game.FindChild("ArmyRosterFrame", true, false) as Control;
        private readonly Control header = game.FindChild("ArmyCommandBanner", true, false) as Control;
        private Campaign World => game.VerificationWorld;
        private int MinimumRows => panel.Size.Y >= 700 ? 12 : 7;
        private Army[] units;

        public async Task Run(string shell)
        {
            units = World.Armies.Where(a => ArmyInteraction.CanSelect(World, a) && a.Personnel > 0)
                .OrderBy(a => a.Id).Take(106).ToArray();
            if (!IsReady(shell)) return;
            var expected = CampaignFingerprint.Of(World);
            CheckRosterNames();
            await CheckSmallSelection();
            await CheckCommandPages();
            await CheckPaging();
            await CheckTypeSelection();
            await CheckLastDivision();
            await CheckBook();
            probe.Check(World.IsPaused && World.Commands.Count == 0 && CampaignFingerprint.Of(World) == expected,
                "all page, draft and selection changes preserve the campaign");
        }

        private bool IsReady(string shell)
        {
            var viewport = game.GetViewport();
            var sections = Find("ArmySections");
            bool ready = units.Length == 106 && list is not null && tabs is not null && header is not null &&
                panel is not null && frame is not null && sections is not null && game.IsNewShellActive == (shell == "new");
            probe.Check(ready, $"army workspace loaded shell={shell} canvas={viewport.GetVisibleRect().Size} touch={touch} language={Loc.Language}");
            return ready;
        }

        private void CheckRosterNames()
        {
            var sortedNames = new[] { "106. Unit", "2. Unit", "10. Unit", "1. Unit", "02. Unit", "2. Unit 10", "2. Unit 3" }
                .OrderBy(x => x, ArmyRosterNames.Instance);
            probe.Check(sortedNames.SequenceEqual(new[] { "1. Unit", "2. Unit", "02. Unit", "2. Unit 3", "2. Unit 10", "10. Unit", "106. Unit" }) &&
                ArmyRosterNames.Instance.Compare("HQ 92233720368547758080", "HQ 100000000000000000000") < 0,
                "numeric runs use magnitude and stable leading-zero ties without integer overflow");
        }

        private Control Find(string name) => game.FindChild(name, true, false) as Control;
        private Button Btn(string name) => Find(name) as Button;
        private Button[] TypeButtons() => Find("ArmyTemplateSection").FindChildren("ArmyTemplateChoice_*", "Button", true, false)
            .OfType<Button>().Where(b => b.IsVisibleInTree()).ToArray();
        private static string TypeId(Button b) => b.GetMeta("army_template").AsString();

        private async Task Press(Button button, string name)
        {
            if (touch) await probe.PressRosterTarget(button, name, true);
            else await probe.ClickCampaignIdentity(button, name);
            await probe.Wait(.13);
        }

        private async Task Pick(Army[] selected)
        {
            game.VerificationPickOrderUnits(selected);
            await probe.Wait(.22);
            if (!game.VerificationOrderRosterShown) await Press(Btn("ArmyStripRoster"), "show roster");
            probe.Check(game.VerificationPickedArmies(selected) && game.VerificationArmyOrdersVisible,
                "new selection opens the roster and its orders, count=" + selected.Length);
        }

        private void CheckList(Army[] selected, string stage, int minimum)
        {
            var displayed = selected.Select(a => game.VerificationRosterButton(a.Id))
                .Where(b => b is not null && b.IsVisibleInTree() && list.GetGlobalRect().Encloses(b.GetGlobalRect())).ToArray();
            GD.Print($"ARMY_WORKSPACE {stage} count={selected.Length} visible={displayed.Length} " +
                $"panel={panel.GetGlobalRect()} header={header.GetGlobalRect()} list={list.GetGlobalRect()} " +
                $"deck={tabs.GetGlobalRect()} page={tabs.CurrentTab} scroll={list.ScrollVertical}");
            probe.CheckFits(panel, stage);
            probe.Check(list.IsVisibleInTree() && frame.IsVisibleInTree() && displayed.Length >= minimum &&
                displayed.All(b => !b.Disabled && b.Size.Y >= (touch ? 44 : 30)),
                $"{stage} at least {minimum} whole, selectable rows, got {displayed.Length}");
            probe.Check(!list.GetGlobalRect().Intersects(tabs.GetGlobalRect()) &&
                panel.GetGlobalRect().Grow(1).Encloses(tabs.GetGlobalRect()) && header.Size.Y <= 68,
                stage + " compact header and disjoint roster and actions");
            CheckHeader(stage);
            probe.Check(game.VerificationOrderSelection(selected) && World.IsPaused &&
                game.VerificationGlobe.VerificationArmyIdsMatch(selected.Select(a => a.Id)),
                stage + " roster and map recipients agree");
        }

        private void CheckHeader(string stage)
        {
            if (!header.IsVisibleInTree()) return;
            foreach (var id in new[] { "ArmySelectionTitle", "ArmySelectionCount" })
                probe.Check(Find(id) is Label label && label.Text.Length > 0 &&
                    label.GetThemeFont("font").GetStringSize(label.Text, fontSize: label.GetThemeFontSize("font_size")).X <= label.Size.X + 1,
                    stage + " common selection label fits " + id);
        }

        private void CheckButton(string id)
        {
            var b = Btn(id);
            probe.Check(b is not null && b.IsVisibleInTree() && b.Size.Y >= (touch ? 44 : 30) &&
                panel.GetGlobalRect().Grow(1).Encloses(b.GetGlobalRect()) &&
                b.GetThemeFont("font").GetStringSize(b.Text, fontSize: b.GetThemeFontSize("font_size")).X
                    <= b.Size.X - b.GetThemeStylebox("normal").GetMinimumSize().X + 1,
                $"full action {id} text={b?.Text} bounds={b?.GetGlobalRect()}");
        }

        private async Task CheckSmallSelection()
        {
            var small = units.Take(14).ToArray();
            await Pick(small);
            CheckList(small, "fourteen", MinimumRows);
            foreach (var id in new[] { "ArmyPageRoster", "ArmyPageOrders", "ArmyPageStance", "ArmyPageHQ",
                "ArmyPageDoctrines", "ArmyChooseSeveral", "ArmyChooseTypes" })
                CheckButton(id);
            probe.Check(!game.VerificationArmyBookPrepared, "the doctrine book is lazy");
            await probe.Capture("army-workspace-roster");
            await Press(Btn("ArmyChooseSeveral"), "begin choosing");
            CheckList(small, "draft", panel.Size.Y >= 700 ? 13 : 8);
            CheckButton("ArmyChooseApply");
            CheckButton("ArmyChooseCancel");
            CheckButton("ArmyChooseTypes");
            await probe.Capture("army-workspace-draft");
            var first = small.OrderBy(a => a.Name, ArmyRosterNames.Instance).First();
            var last = small.OrderBy(a => a.Name, ArmyRosterNames.Instance).Last();
            if (touch)
                await probe.VerifyRosterTouchSpan(game, first, small);
            else probe.Check(Find("ArmyRosterStats_" + first.Id) is null && Find("EquipmentBar_" + first.Id)?.MouseFilter ==
                Control.MouseFilterEnum.Stop, "desktop retains the separate equipment tooltip");
            await Press(game.VerificationRosterButton(first.Id), "mark first");
            await Press(game.VerificationRosterButton(last.Id), "mark last");
            probe.Check(!Btn("ArmyChooseApply").Disabled && game.VerificationOrderSelection(small),
                "a draft preserves the real selection until applied");
            await Press(Btn("ArmyChooseApply"), "apply two");
            CheckList(small.Where(a => a == first || a == last).ToArray(), "pair", 2);
            probe.Check(Find("ArmyDivisionBrief_0")?.IsVisibleInTree() != true && Find("ArmyDivisionBrief_1") is null,
                "two units share one roster without a duplicate list of cards");
            probe.Check(Find("ArmySelectionDetails") is Label pair && pair.Text.Contains(
                (first.Personnel + last.Personnel).ToString("N0", Loc.InterfaceCulture), StringComparison.Ordinal),
                "multiple-unit subtitle uses the selected language's manpower grouping");
            await probe.Capture("army-workspace-pair");

            var trio = units.Take(3).ToArray();
            await Pick(trio);
            CheckList(trio, "trio", 3);
            probe.Check(Find("ArmyTemplateSection")?.IsVisibleInTree() == false && TypeButtons().Length == 0,
                "a trio never repeats the same three units under a type heading");
            CheckButton("ArmyChooseTypes");
            probe.Check(!list.GetVScrollBar().Visible &&
                Find("ArmyDivisionBrief_0")?.IsVisibleInTree() != true && Find("ArmyDivisionBrief_1") is null,
                "a three-division roster needs neither paging nor three extra cards");
            await probe.Capture("army-workspace-trio");
        }

        private async Task CheckCommandPages()
        {
            var book = units.Take(93).ToArray();
            await Pick(book);
            var panelWidth = panel.Size.X;
            foreach (var (page, index) in new[] { ("Orders", 0), ("Stance", 1), ("HQ", 2), ("Doctrines", 3) })
            {
                await Press(Btn("ArmyPage" + page), page);
                CheckCommandSpace(book, page);
                probe.Check(tabs.CurrentTab == index && tabs.Size.Y >= (panel.Size.Y >= 700 ? 220 : 170),
                    page + " gets an independently usable command area");
                probe.Check(panel.Size.X <= panelWidth + 1, $"{page} does not grow the panel into the command dock");
                if (page == "Orders") { CheckButton("ReturnSelectedToHomeland"); CheckButton("WithdrawSelectedDivisions"); }
                if (page == "Doctrines") probe.Check(game.VerificationDoctrineVisible, "93 divisions and live doctrines share the workspace");
                if (page == "Stance") { CheckButton("ArmyStanceCautious"); CheckButton("ArmyPriorityHigh"); }
                if (page == "HQ") { CheckButton("ArmyHQNewGroup"); CheckButton("ArmyHQDisband"); }
                await probe.Capture("army-workspace-" + page.ToLowerInvariant());
                await Press(Btn("ArmyPageRoster"), "return from " + page);
                CheckList(book, "return from " + page, MinimumRows);
            }
        }

        private void CheckCommandSpace(Army[] book, string page)
        {
            if (frame.IsVisibleInTree())
                CheckList(book, page, panel.Size.Y >= 700 ? 7 : 6);
            else
            {
                probe.Check(panel.Size.Y < 700 && !list.IsVisibleInTree() && tabs.Size.Y > panel.Size.Y * .62f &&
                    header.IsVisibleInTree() && game.VerificationOrderSelection(book) &&
                    game.VerificationGlobe.VerificationArmyIdsMatch(book.Select(a => a.Id)),
                    $"{page} uses the short screen for commands and keeps all 93 recipients");
                CheckButton("ArmyPageRoster");
            }
        }

        private async Task CheckPaging()
        {
            await Pick(units);
            CheckList(units, "106 after doctrine", MinimumRows);
            probe.Check(game.VerificationRosterButton(units[0].Id)?.GetParent().GetIndex() == 0 &&
                game.VerificationRosterButton(units[1].Id)?.GetParent().GetIndex() == 1,
                "the first two real divisions are neighbours in the rendered roster");
            await probe.Capture("army-workspace-many");
            CheckButton("ArmyRosterNext");
            CheckButton("ArmyRosterPrevious");
            await Press(Btn("ArmyRosterNext"), "next roster page");
            probe.Check(list.ScrollVertical > 0 && game.VerificationOrderSelection(units),
                "page down reveals different divisions without changing the order recipients");
            await Press(Btn("ArmyRosterPrevious"), "previous roster page");
            probe.Check(list.ScrollVertical == 0 && game.VerificationOrderSelection(units),
                "page up returns to the first row");
        }

        private async Task CheckTypeSelection()
        {
            var counts = units.GroupBy(a => a.TemplateId ?? "").ToDictionary(g => g.Key, g => g.Count());
            await Press(Btn("ArmyChooseTypes"), "choose by division type");
            var types = TypeButtons();
            CheckButton("ArmyChooseTypes");
            CheckButton("ArmyChooseCancel");
            probe.Check(!frame.IsVisibleInTree() && types.Length == counts.Count && types.Length > 1 &&
                types.Select(TypeId).Distinct().Count() == types.Length && types.All(b => !b.Disabled &&
                b.Size.Y >= (touch ? 44 : 34) && counts.TryGetValue(TypeId(b), out int n) &&
                b.Text == Loc.Format("army.workspace.type_marked", Loc.Get(UnitTypeCatalog.Get(TypeId(b)).Name), 0, n)),
                $"all {counts.Count} current template names and totals are available, even with repeated icons");
            probe.Check(Btn("ArmyChooseApply").Disabled && game.VerificationOrderSelection(units),
                "opening the type picker does not mark, order or change divisions");
            await probe.Capture("army-workspace-types");
            await Press(Btn("ArmyChooseTypes"), "return to manual marks");
            await Press(game.VerificationRosterButton(units[0].Id), "mark one manually");
            await Press(Btn("ArmyChooseTypes"), "combine types with manual marks");
            var type = TypeButtons().FirstOrDefault(b => TypeId(b) != units[0].TemplateId);
            probe.Check(type is not null, "another template can be added to the manual mark");
            if (type is not null)
            {
                string key = TypeId(type);
                var combined = units.Where(a => a == units[0] || a.TemplateId == key).ToArray();
                await Press(type, "mark named template");
                CheckList(units, "marked by type", MinimumRows);
                CheckButton("ArmyChooseTypes");
                probe.Check(!Btn("ArmyChooseApply").Disabled && !game.VerificationOrderArmed && World.Commands.Count == 0 &&
                    Btn("ArmyChooseTypes").Text == Loc.Format("army.workspace.type_count", combined.Length, units.Length),
                    "one tap adds matching divisions to the existing draft and arms no order");
                await probe.Capture("army-workspace-marked");
                await Press(Btn("ArmyChooseApply"), "apply combined group");
                probe.Check(game.VerificationOrderSelection(combined) && game.VerificationPickedArmies(combined),
                    "Apply retains the manual unit and only the chosen template, in original recipient order");
            }
            await CheckOrdersFilter();
        }

        private async Task CheckOrdersFilter()
        {
            await Pick(units);
            await Press(Btn("ArmyPageOrders"), "orders for named templates");
            probe.Check(TypeButtons().Length == 0 && !Find("ArmyTemplateSection").IsVisibleInTree(),
                "Orders shows no second scrolling list of templates");
            CheckButton("ArmyChooseTypes");
            await Press(Btn("ArmyChooseTypes"), "open template filter from orders");
            var shortcut = TypeButtons().FirstOrDefault();
            probe.Check(shortcut is not null && !frame.IsVisibleInTree(), "Orders opens the same explicit type picker");
            if (shortcut is not null)
            {
                int n = units.Count(a => (a.TemplateId ?? "") == TypeId(shortcut));
                await Press(shortcut, "mark type from composition");
                probe.Check(Btn("ArmyChooseTypes").Text == Loc.Format("army.workspace.type_count", n, units.Length) &&
                    game.VerificationOrderSelection(units), "orders shortcut starts an independent draft");
                await Press(Btn("ArmyChooseCancel"), "discard template marks");
                CheckList(units, "cancel by type", MinimumRows);
            }
        }

        private async Task CheckLastDivision()
        {
            await probe.CheckEntireRoster(game, units);
            var tail = units.OrderBy(a => a.Name, ArmyRosterNames.Instance).Last();
            await Press(game.VerificationRosterButton(tail.Id), "last division");
            CheckList(new[] { tail }, "single", 1);
            string equipment = (Find("ArmyBriefEquipment_0") as Label)?.Text;
            var expectedEquipment = string.Format(Loc.InterfaceCulture, Loc.Get("Equipment: {0:P0} · experience: {1:P0}"),
                tail.Equipment, tail.Experience);
            var expectedMen = string.Format(Loc.InterfaceCulture, Loc.Get("Manpower: {0:N0} of {1:N0}"), tail.Personnel, tail.MaxPersonnel);
            probe.Check(Find("ArmyDivisionBrief_0")?.IsVisibleInTree() == true && Find("ArmyDivisionBrief_1") is null &&
                (Find("ArmyBriefMen_0") as Label)?.Text == expectedMen && equipment == expectedEquipment,
                "one selection shows one brief with localized live strength and equipment");
            await probe.Capture("army-workspace-single");
            var stats = Find("ArmyTemplateStats") as Label;
            var template = UnitTypeCatalog.Get(tail.TemplateId);
            probe.Check(Find("ArmySelectionDetails") is Label detail && detail.Text.Contains(Loc.Get(template.Name)) &&
                detail.Text.Contains(tail.Personnel.ToString("N0", Loc.InterfaceCulture)) && TypeButtons().Length == 0,
                "single-unit subtitle matches its type and strength without a disabled type picker");
            probe.Check(stats?.IsVisibleInTree() == true && stats.Text.Contains(template.SoftAttack.ToString("0.##", Loc.InterfaceCulture)) &&
                stats.Text.Contains(template.CombatWidth.ToString("0.##", Loc.InterfaceCulture)) &&
                stats.Text.Contains(template.Piercing.ToString("0.##", Loc.InterfaceCulture)),
                "the template's own attack, width and piercing are readable without a hover");
            if (stats is not null && tabs.GetCurrentTabControl() is ScrollContainer orders)
            {
                orders.EnsureControlVisible(stats);
                await probe.Wait(.16);
                probe.Check(orders.GetGlobalRect().Grow(1).Encloses(stats.GetGlobalRect()) && stats.GetLineCount() == 4,
                    $"template profile fits the order area, text={stats.GetGlobalRect()} area={orders.GetGlobalRect()}");
                if (orders.ScrollVertical > 0) await probe.Capture("army-workspace-template");
            }
        }

        private async Task CheckBook()
        {
            game.VerificationResetArmyOrdersPanel();
            game.VerificationOpenArmyDoctrines();
            await probe.Wait(.3);
            probe.Check(game.VerificationDoctrineVisible && !frame.IsVisibleInTree() && tabs.Size.Y > panel.Size.Y * .65f,
                "without divisions the doctrine page uses the whole panel instead of an empty roster");
            probe.Check(Find("ArmyDoctrineShelfHeading") is Label shelf && shelf.GetLineCount() <= 3,
                "the narrow doctrine shelf count wraps as a sentence");
            await probe.Capture("army-workspace-book");
        }
    }

    private async Task VerifyRosterTouchSpan(DealOrForceGame game, Army first, Army[] original)
    {
        var list = game.VerificationRosterScroll;
        var viewport = game.GetViewport();
        var world = game.VerificationWorld;
        Control Part(string name) => game.FindChild(name + first.Id, true, false) as Control;
        var apply = game.FindChild("ArmyChooseApply", true, false) as Button;
        async Task Swipe(Control control, string caption)
        {
            var start = control.GetGlobalTransformWithCanvas() * (control.Size * .5f);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = start, Pressed = true }, true);
            var step = new Vector2(0, -16);
            for (int i = 1; i <= 6; i++)
                viewport.PushInput(new InputEventScreenDrag { Index = 0, Position = start + step * i, Relative = step }, true);
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = start + step * 6 }, true);
            await Wait(.25);
            Check(list.ScrollVertical > 0 && apply.Disabled && game.VerificationOrderSelection(original),
                "a swipe from " + caption + " scrolls without marking or ordering");
            list.ScrollVertical = 0;
            await Wait(.15);
        }

        await Swipe(game.VerificationRosterButton(first.Id), "the unit name");
        var stats = Part("ArmyRosterStats_") as Button;
        var meter = Part("EquipmentBar_");
        var status = Part("StaffReason_");
        Check(stats is not null && meter is not null && status is not null &&
            stats.GetGlobalRect().Encloses(meter.GetGlobalRect()) && stats.GetGlobalRect().Encloses(status.GetGlobalRect()) &&
            stats.Size.Y >= 44 && status is Label text && text.Text != Loc.Get("No staff role"),
            $"full-height target covers the meters and activity caption target={stats?.GetGlobalRect()}");
        if (stats is null || meter is null) return;
        await Swipe(meter, "the equipment meter");
        await PressRosterTarget(stats, "mark from the equipment meter", true);
        Check(!apply.Disabled && game.VerificationOrderSelection(original), "one meter tap marks only the draft");
        await PressRosterTarget(stats, "unmark from the equipment meter", true);
        Check(apply.Disabled && game.VerificationOrderSelection(original), "the second meter tap clears the mark");

        // Simulate the roster's transition into battle, without creating an
        // engagement or a combat command. Restore the exact ID even on failure.
        var previous = first.BattleId;
        void SetBattle(int id)
        {
            world.AccessGate.EnterWrite();
            try { first.BattleId = id; }
            finally { world.AccessGate.ExitWrite(); }
            game.VerificationRosterRefresh();
        }
        try
        {
            SetBattle(int.MaxValue);
            await Wait(.18);
            var jump = Part("SupplyStatus_") as Button;
            Check(jump is not null && jump.Size.X >= 44 && jump.Size.Y >= 44 &&
                !jump.GetGlobalRect().Intersects(Part("ArmyRosterStats_").GetGlobalRect()),
                "battle shortcut keeps its own disjoint touch target");
            await PressRosterTarget(jump, "battle shortcut beside the meters", true);
            Check(apply.Disabled && game.VerificationOrderSelection(original), "the battle target cannot mark a division");
        }
        finally { SetBattle(previous); }
        await Wait(.15);
    }
}
