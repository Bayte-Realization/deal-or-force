using DealOrForce.Simulation;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyPhoneAgenda(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments || !Platform.GodotPlatformBridge.EmulatedPhone)
            throw new InvalidOperationException("The phone agenda probe uses an isolated, rendered phone profile.");
        var world = game.VerificationWorld;
        var language = Loc.Language;
        var shell = SettingsCatalog.Chosen("ui_shell");
        try
        {
            await ConfigureVerificationWindow();
            game.VerificationPause();
            game.VerificationOrderObserver(false);
            CloseTourScreens(game);
            world.AccessGate.EnterWrite();
            try
            {
                world.FinishStep();
                world.ConfigureSinglePlayer((world.NationByTag("POL") ?? world.Player).Id);
                world.IsPaused = true;
            }
            finally { world.AccessGate.ExitWrite(); }
            foreach (var layout in new[] { "new", "classic" })
            {
                game.ApplySettingChoice("ui_shell", layout);
                await Wait(.35);
                foreach (var lang in new[] { "russian", "english" })
                {
                    Loc.Language = lang;
                    game.Call("RefreshLocalisedText");
                    game.Call("OpenScreen", "Decisions");
                    await Wait(.5);
                    await VerifyPhoneAgendaList(game, layout, lang);
                    game.Call("CloseSidePanel");
                    await Wait(.2);
                }
            }
        }
        finally
        {
            game.Call("CloseSidePanel");
            SettingsCatalog.Store("ui_shell", shell);
            Loc.Language = language;
        }
    }

    private async Task VerifyPhoneAgendaList(DealOrForceGame game, string layout, string language)
    {
        var world = game.VerificationWorld;
        string slug = layout + "-" + language + "-" + GetTree().Root.Size.X;
        T Find<T>(string name) where T : Control => game.FindChild(name, true, false) as T;
        var panel = Find<Control>("CampaignDossier");
        var list = Find<ScrollContainer>("AgendaListScroll");
        var article = Find<ScrollContainer>("AgendaDetailScroll");
        var back = Find<Button>("AgendaBackToList");
        var search = Find<LineEdit>("AgendaSearch");
        var section = Find<OptionButton>("AgendaSection");
        var status = Find<OptionButton>("AgendaStatus");
        var date = Find<Control>(layout == "new" ? "ShellDatePlate" : "DatePlate");
        var mail = Find<Control>(layout == "new" ? "ShellBriefingMail" : "DatePlateDeals");
        Check(panel?.IsVisibleInTree() == true && list is not null && article is not null && section is not null &&
            status is not null && back is not null && search is not null, slug + " touch agenda mounted");
        if (panel is null || list is null || article is null || back is null || search is null || section is null || status is null) return;
        var before = CampaignFingerprint.Of(world);
        var bounds = panel.GetGlobalRect().Grow(1f);
        CheckFits(panel, slug + " decisions");
        Check(date?.IsVisibleInTree() == true && mail?.IsVisibleInTree() == true &&
            !panel.GetGlobalRect().Intersects(date.GetGlobalRect()) && !panel.GetGlobalRect().Intersects(mail.GetGlobalRect()),
            slug + " inbox and clock clear of decisions");
        CheckVisibleFilters();
        void CheckVisibleFilters()
        {
            foreach (var field in new Control[] { section, status, search })
                Check(field.IsVisibleInTree() && field.Size.Y >= 42 && bounds.Encloses(field.GetGlobalRect()),
                    $"{slug} touch filter {field.Name} {field.GetGlobalRect()} inside {bounds}");
        }
        Button[] Rows() => list.FindChildren("AgendaChoice_*", "Button", true, false).OfType<Button>()
            .Where(item => item.IsVisibleInTree() && list.GetGlobalRect().Grow(1f).Encloses(item.GetGlobalRect()) &&
                bounds.Encloses(item.GetGlobalRect())).OrderBy(item => item.GlobalPosition.Y).ToArray();
        void CheckNames(Button[] rows)
        {
            foreach (var row in rows)
            {
                var name = row.FindChild("AgendaChoiceName", true, false) as Label;
                var state = row.FindChild("AgendaChoiceStatus", true, false) as Label;
                bool Readable(Label field, int minWidth) => field is not null && field.IsVisibleInTree() &&
                    !string.IsNullOrWhiteSpace(field.Text) && field.Size.X >= minWidth &&
                    field.GetLineCount() > 0 && field.GetVisibleLineCount() >= field.GetLineCount() &&
                    field.Size.Y >= field.GetLineHeight() && row.GetGlobalRect().Grow(1).Encloses(field.GetGlobalRect());
                Check(Readable(name, 150) && Readable(state, 20) &&
                    !name.GetGlobalRect().Intersects(state.GetGlobalRect()) && row.AccessibilityName.Contains(name.Text),
                    $"{slug} initiative '{name?.Text}' {name?.GetGlobalRect()} lines={name?.GetVisibleLineCount()}/{name?.GetLineCount()} state={state?.GetGlobalRect()}");
            }
        }
        void Select(OptionButton picker, int index)
        {
            picker.Select(index);
            picker.EmitSignal(OptionButton.SignalName.ItemSelected, index);
        }
        Select(section, (int)AgendaWorkspace.Section.Decisions);
        Select(status, (int)AgendaWorkspace.Filter.All);
        search.Text = "";
        search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
        await Wait(.25);
        foreach (var picker in new[] { section, status })
        {
            var popup = picker.GetPopup();
            int opens = 0, hides = 0, touchDown = 0, mouseDown = 0;
            void Opened() => opens++;
            void Hidden() => hides++;
            void Delivered(InputEvent input)
            {
                if (input is InputEventScreenTouch { Pressed: true }) touchDown++;
                if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) mouseDown++;
            }
            popup.AboutToPopup += Opened;
            popup.PopupHide += Hidden;
            picker.GuiInput += Delivered;
            // Feed a single physical contact into Godot. A direct PushInput
            // plus a second, hand-delivered mouse down may dismiss a menu
            // that already opened on the first input.
            var view = game.GetViewport();
            var point = picker.GetGlobalTransformWithCanvas() * (picker.Size * .5f);
            view.PushInput(new InputEventMouseMotion { Position = point }, true);
            var hit = view.GuiGetHoveredControl();
            Check(hit == picker, $"{slug} touch target {picker.Name} hit={hit?.Name}");
            var position = view.GetFinalTransform() * point;
            Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = position, Pressed = true });
            await Wait(.08);
            bool held = popup.Visible;
            Input.ParseInputEvent(new InputEventScreenTouch { Index = 0, Position = position, Pressed = false });
            await Wait(.18);
            bool released = popup.Visible;
            game.Call("ShowDecisionsScreen");
            await Wait(.12);
            popup.AboutToPopup -= Opened;
            popup.PopupHide -= Hidden;
            picker.GuiInput -= Delivered;
            GD.Print($"AGENDA_POPUP {slug} {picker.Name} emulate={Input.EmulateMouseFromTouch} touch={touchDown} mouse={mouseDown} openings={opens} hides={hides} held={held} released={released} refreshed={popup.Visible}");
            var area = new Rect2(popup.Position - (popup.IsEmbedded() ? Vector2I.Zero : GetTree().Root.Position), popup.Size);
            Check(opens == 1 && hides == 0 && released && popup.Visible && popup.ItemCount == 4 &&
                game.GetViewportRect().Grow(1).Encloses(area) &&
                (date is null || !area.Intersects(date.GetGlobalRect())) && (mail is null || !area.Intersects(mail.GetGlobalRect())),
                $"{slug} touch opens {picker.Name} above the live dossier within the screen and clear of the clock {area}");
            if (picker == section && language == "russian") await Capture("agenda-menu-" + slug);
            popup.Hide();
            await Wait(.12);
        }
        var visible = Rows();
        CheckNames(visible);
        Check(visible.Length >= 6 && visible.All(button => button.Size.Y >= 42f) &&
            visible.Zip(visible.Skip(1), (a,b) => !a.GetGlobalRect().Intersects(b.GetGlobalRect())).All(ok => ok),
            $"{slug} visible complete rows={visible.Length} list={list.GetGlobalRect()} panel={bounds}");
        Check(!article.IsVisibleInTree() && game.VerificationPhoneAction?.IsVisibleInTree() == false,
            slug + " browsing cannot enact a decision");
        await Capture("agenda-list-" + slug);
        if (visible.Length < 3) return;
        PressEventControl(game, visible[^2], -110);
        await Wait(.45);
        Check(list.IsVisibleInTree() && list.ScrollVertical > 0 && !article.IsVisibleInTree(),
            slug + " swiping on a row scrolls without opening it");
        visible = Rows();
        if (visible.Length == 0) { Check(false, slug + " no rows after swipe"); return; }
        CheckNames(visible);
        var originalScroll = list.ScrollVertical;
        var target = visible[visible.Length / 2];
        var expected = (target.FindChild("AgendaChoiceName", true, false) as Label)?.Text;
        bool down = false, activated = false;
        void Down() => down = true;
        void Pressed() => activated = true;
        target.ButtonDown += Down;
        target.Pressed += Pressed;
        PressEventControl(game, target);
        target.ButtonDown -= Down;
        target.Pressed -= Pressed;
        await Wait(.28);
        var actual = Find<Label>("AgendaTitle")?.Text;
        Check(down && activated && article.IsVisibleInTree() && !list.IsVisibleInTree() &&
            back.IsVisibleInTree() && actual == expected,
            $"{slug} one touch shows the exact item {target.Name}, down={down} activated={activated} '{expected}' -> '{actual}'");
        var action = game.VerificationPhoneAction;
        Check(action?.IsVisibleInTree() == true && action.Size.Y >= 44 && bounds.Encloses(action.GetGlobalRect()) &&
            bounds.Encloses(back.GetGlobalRect()) && !action.GetGlobalRect().Intersects(back.GetGlobalRect()),
            slug + " back and action are separate, reachable targets");
        await Capture("agenda-detail-" + slug);
        if (!back.IsVisibleInTree()) return;
        PressEventControl(game, back);
        await Wait(.28);
        Check(list.IsVisibleInTree() && !article.IsVisibleInTree() && Math.Abs(list.ScrollVertical - originalScroll) <= 1,
            $"{slug} back restores scroll {originalScroll} -> {list.ScrollVertical}");
        Select(status, (int)AgendaWorkspace.Filter.Ready);
        await Wait(.18);
        Check(Rows().Length > 0 && Rows().All(b => b.AccessibilityName.Contains(Loc.Get("Agenda status: Ready"))),
            slug + " readiness filter uses the decision catalogue");
        Select(status, (int)AgendaWorkspace.Filter.All);
        var first = AgendaWorkspace.Entries(world, world.Player, AgendaWorkspace.Section.Decisions).First();
        search.Text = first.Id;
        search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
        await Wait(.2);
        Check(Rows().Any(r => r.AccessibilityName.Contains(Loc.Get(first.Name))), slug + " search finds a real initiative");
        search.Text = "";
        search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
        foreach (var choice in new[] { AgendaWorkspace.Section.Promises, AgendaWorkspace.Section.Goals })
        {
            Select(section, (int)choice);
            await Wait(.16);
            var expectedRows = AgendaWorkspace.Entries(world, world.Player, choice);
            Check(expectedRows.Count == 0 ? Find<Label>("AgendaListEmpty")?.IsVisibleInTree() == true :
                Rows().Any(r => r.AccessibilityName.Contains(Loc.Get(expectedRows[0].Name))), slug + " " + choice + " list");
        }
        game.VerificationSelectAgenda(AgendaWorkspace.Section.Decisions, first.Id);
        await Wait(.2);
        Check(article.IsVisibleInTree() && game.VerificationPhoneAction?.Name == "Decision_" + first.Id,
            slug + " decision link goes directly to its actual action");
        PressEventControl(game, back);
        await Wait(.22);
        Check(before == CampaignFingerprint.Of(world) && world.IsPaused, slug + " inspection never signs, spends or advances time");
    }

    // Scenario probes should open the actual catalogue row on both layouts.
    // A deep link would conceal failures to expose the historical initiative.
    private async Task<int> OpenAgendaDecision(DealOrForceGame game, string id)
    {
        int index;
        if (game.FindChild("AgendaListScroll", true, false) is ScrollContainer scroll && scroll.IsVisibleInTree())
        {
            index = game.VerificationAgendaIndex(id);
            if (index < 0) return -1;
            if (index > 1)
            {
                scroll.ScrollVertical = game.VerificationAgendaTop(index);
                await Wait(.18);
            }
            var hit = game.VerificationAgendaButton(id);
            if (hit is null || !hit.IsVisibleInTree() || !scroll.GetGlobalRect().Grow(1).Encloses(hit.GetGlobalRect())) return -1;
            PressEventControl(game, hit);
        }
        else if (game.FindChild("AgendaEntries", true, false) is ItemList entries && entries.IsVisibleInTree())
        {
            index = Enumerable.Range(0, entries.ItemCount).FirstOrDefault(i => entries.GetItemMetadata(i).AsString() == id, -1);
            if (index < 0) return -1;
            entries.Select(index);
            entries.EnsureCurrentIsVisible();
            entries.EmitSignal(ItemList.SignalName.ItemSelected, index);
            Check(entries.GetSelectedItems().SequenceEqual(new[] { index }), id + " retains its selected row");
        }
        else return -1;
        await Wait(.3);
        Check(game.VerificationAgendaSelection == id && game.VerificationPhoneAction?.IsVisibleInTree() == true &&
            game.VerificationPhoneAction.Name == "Decision_" + id, id + " selection opens its exact action");
        return index;
    }
}

public partial class DealOrForceGame
{
    internal Button VerificationPhoneAction => _agendaApply;
    internal string VerificationAgendaSelection => _agendaSelected;
    internal int VerificationAgendaCount => _agendaPageRows.Count;
    internal int VerificationAgendaIndex(string id) => _agendaPageRows.FindIndex(row => row.Id == id);
    internal int VerificationAgendaTop(int index) => (int)(index * AgendaRowStep);
    internal Button VerificationAgendaButton(string id) => _phoneAgendaRows.Find(row => row.Id == id && row.Hit.Visible)?.Hit;
}
