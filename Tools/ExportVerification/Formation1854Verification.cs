using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // One day-zero seat per clean export profile. OpenAtlas1854 uses the actual New Campaign entry.
    // --verify-formations-1854-only --formation-country PAP|SAR|PRU|SAU|JAB [--atlas-map world_tactical]
    private async Task VerifyFormations1854(DealOrForceGame game, string[] args)
    {
        var tag = AtlasOption(args, "--formation-country", "").ToUpperInvariant();
        var id = tag switch
        {
            "PAP" or "SAR" => "italian_unification",
            "PRU" => "german_unification",
            "SAU" or "JAB" => "arabian_unification",
            _ => throw new ArgumentException("Expected --formation-country PAP, SAR, PRU, SAU or JAB")
        };
        var world = game.VerificationWorld;
        var map = AtlasOption(args, "--atlas-map", MapCatalog.TacticalId);
        var prefix = $"Deal-or-Force-1854-{map}-{tag}-{Loc.Language}-";
        var root = GetTree().Root;
        var until = Time.GetTicksMsec() + 20000;
        while (Time.GetTicksMsec() < until && (!game.VerificationGlobe.IsMapPresentationReady ||
            game.VerificationGlobe.LoadingInputBlocked || Find<LineEdit>("PickerCountrySearch")?.IsVisibleInTree() != true))
            await Wait(.15);
        var player = world.NationByTag(tag);
        var valid = world.MapId == map && MapCatalog.ActiveMapId == map && world.ScenarioId == "1854" &&
            world.HistoryFolder == "1854" && world.Date.Year == 1854 && world.ElapsedDays == 0;
        if (!await Require(valid, "opening-world")) return;
        if (player is null || !world.HasOwnedLand(player))
        {
            GD.Print($"FORMATION1854_UNAVAILABLE country={tag} map={map} scenario={world.ScenarioId}");
            await Require(false, "country-has-no-land-or-is-absent");
            return;
        }
        if (!await TypeSearch(Find<LineEdit>("PickerCountrySearch"), tag, "country")) return;
        var row = Find<Button>("PickerCountryRow0");
        var exact = (row?.FindChild("PickerCountryTag", true, false) as Label)?.Text == tag;
        if (!await Require(exact, "picker-exact-match") || !await ClickCampaignIdentity(row, "choose " + tag)) return;
        await Wait(.4);
        if (!await Require(game.VerificationPickerUsesNation(player), "highlight")) return;
        await Capture(prefix + "01-picker");
        if (!await ClickCampaignIdentity(Find<Button>("PickerBeginButton"), "start " + tag)) return;
        await Wait(1.5);
        bool AtStart() => game.VerificationWorld == world && world.Player == player && player.IsHuman &&
            !world.ObserverMode && world.IsPaused && world.ElapsedDays == 0 && game.IsNewShellActive;
        if (!await Require(AtStart(), "human-paused-day-zero")) return;
        if (!await ClickCampaignIdentity(Find<Button>("ShellRail_Decisions"), "Decisions")) return;
        await Wait(.35);
        if (!await ClickCampaignIdentity(game.VerificationFormationTab, "Formable nations")) return;
        await Wait(.45);
        var definition = FormableNations.Find(world, id);
        var search = Find<LineEdit>("FormationSearch");
        var touchCatalogue = Find<ScrollContainer>("FormationListScroll")?.IsVisibleInTree() == true;
        if (!await Require(definition is not null && FormableNations.Eligible(world, player, definition) &&
            game.VerificationNormalFormationList && search?.Text == "" &&
            (touchCatalogue ? game.VerificationFormationIds.Contains(id) : Find<Button>("FormNation_" + id) is not null),
            "eligible-in-ordinary-list")) return;
        var name = Loc.Get(definition.Name);
        var status = FormableNations.Evaluate(world, player, definition);
        GD.Print($"FORMATION1854 country={tag} map={map} project={id} search={name} owned={status.Owned} required={status.Required} total={status.Total} available={status.CanForm}");
        // No "show all", filtering by a private id or force-opening a hidden card.
        if (!await TypeSearch(search, name, "formation")) return;
        if (touchCatalogue)
        {
            var choice = Find<Button>("FormationChoice_" + id);
            if (!await Require(choice is not null && OnScreen(choice), "visible-project-after-search")) return;
            await PressRosterTarget(choice, "open the named unification project", true);
        }
        var action = Find<Button>("FormNation_" + id);
        var progress = Find<ProgressBar>("FormationTerritory_" + id);
        var flag = Find<TextureRect>("FormationFlag_" + id);
        if (!await Require(action is { Disabled: true } && action.IsVisibleInTree() &&
            progress is not null && progress.MaxValue == status.Total && progress.Value == status.Owned &&
            !status.CanForm && status.Total >= status.Required &&
            status.Required > status.Owned && game.VerificationNormalFormationList, "filtered-and-blocked")) return;
        GD.Print($"FORMATION1854_PREVIEW country={tag} visible={flag?.IsVisibleInTree()} texture={flag?.Texture is not null}");
        if (!await Require(flag?.Texture is { } preview && preview.GetWidth() > 0 && preview.GetHeight() > 0 && flag.IsVisibleInTree(), "formation-picture")) return;
        var card = touchCatalogue ? Find<Control>("FormationDetail_" + id) : action.GetParent();
        if (!await Require(card is not null, "project-details")) return;
        var labels = card.FindChildren("*", "Label", true, false).OfType<Label>().Where(l => l.IsVisibleInTree()).ToArray();
        var title = labels.FirstOrDefault(l => l.Text == name);
        var unmet = Loc.Format("Foundation territory secured: {0}/{1}", status.Owned, status.Required);
        var reason = labels.FirstOrDefault(l => l.Text == "• " + unmet);
        if (!await Require(title is not null && reason is not null && status.Requirements.Any(r => !r.Met && r.Label == unmet),
            "territorial-reason-on-same-card")) return;
        await Reveal(title);
        if (!await Require(OnScreen(title), "title-in-view")) return;
        await Capture(prefix + "02-search");
        await Reveal(reason);
        if (!await Require(OnScreen(reason), "reason-in-view")) return;
        await Capture(prefix + "03-reason");

        await Reveal(action);
        if (!await Require(OnScreen(action) && action.Disabled, "disabled-button-in-view")) return;
        var point = Centre(action);
        root.PushInput(new InputEventMouseMotion { Position = point }, true);
        if (!await Require(root.GuiGetHoveredControl() == action, "blocked-button-reached")) return;
        var events = 0;
        var submitted = 0;
        var prior = world.Commands.SubmitInterceptor;
        var fingerprint = CampaignFingerprint.Of(world);
        var cash = player.Treasury;
        var identity = player.FormedNationId;
        var rng = world.Random.State;
        var queued = world.Commands.Count;
        void OnPressed() => events++;
        action.Pressed += OnPressed;
        world.Commands.SubmitInterceptor = command =>
        {
            if (command is FormNationCommand) submitted++;
            return prior?.Invoke(command) == true;
        };
        try
        {
            Click(point);
            await Wait(.25);
        }
        finally
        {
            world.Commands.SubmitInterceptor = prior;
            if (IsInstanceValid(action)) action.Pressed -= OnPressed;
        }
        var safe = AtStart() && events == 0 && submitted == 0 && game.VerificationNormalFormationList &&
            player.FormedNationId == identity && !player.FormedNationHistory.Contains(id) && player.Treasury == cash &&
            world.Random.State == rng && world.Commands.Count == queued && CampaignFingerprint.Of(world) == fingerprint;
        GD.Print($"FORMATION1854_REJECT country={tag} id={id} reason={unmet} pressed={events} submitted={submitted} safe={safe}");
        if (!await Require(safe, "blocked-click-unchanged")) return;
        await Capture(prefix + "04-blocked");

        T Find<T>(string key) where T : Control => game.FindChild(key, true, false) as T;
        async Task<bool> Require(bool ok, string step)
        {
            Check(ok, $"formation 1854 {tag} {step}");
            if (!ok) await Capture(prefix + "FAILED-" + step);
            return ok;
        }
        static Vector2 Centre(Control control) => control.GetGlobalTransformWithCanvas() * (control.Size * .5f);
        bool OnScreen(Control control)
        {
            if (!control.IsVisibleInTree() || control.Size.X < 3 || control.Size.Y < 3) return false;
            var centre = Centre(control);
            if (!root.GetVisibleRect().HasPoint(centre)) return false;
            for (var parent = control.GetParent(); parent is not null; parent = parent.GetParent())
                if (parent is ScrollContainer scroll && !scroll.GetGlobalRect().HasPoint(centre)) return false;
            return true;
        }
        async Task Reveal(Control control)
        {
            for (var parent = control.GetParent(); parent is not null; parent = parent.GetParent())
                if (parent is ScrollContainer scroll) scroll.EnsureControlVisible(control);
            await Wait(.25);
        }
        void Click(Vector2 p)
        {
            root.PushInput(new InputEventMouseButton { Position = p, ButtonIndex = MouseButton.Left,
                ButtonMask = MouseButtonMask.Left, Pressed = true }, true);
            root.PushInput(new InputEventMouseButton { Position = p, ButtonIndex = MouseButton.Left, Pressed = false }, true);
        }
        async Task<bool> TypeSearch(LineEdit edit, string query, string kind)
        {
            if (!await Require(edit is { Editable: true } && edit.Text.Length == 0 && !string.IsNullOrWhiteSpace(query),
                kind + "-editable")) return false;
            await Reveal(edit);
            var point = Centre(edit);
            root.PushInput(new InputEventMouseMotion { Position = point }, true);
            if (!await Require(OnScreen(edit) && root.GuiGetHoveredControl() == edit, kind + "-search-hit")) return false;
            Click(point);
            await Wait(.1);
            if (!await Require(edit.HasFocus(), kind + "-keyboard-focus")) return false;
            foreach (var ch in query)
            {
                var key = (Key)char.ToUpperInvariant(ch);
                root.PushInput(new InputEventKey { Keycode = key, Unicode = ch, Pressed = true }, true);
                root.PushInput(new InputEventKey { Keycode = key, Pressed = false }, true);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            await Wait(.4);
            GD.Print($"FORMATION1854_INPUT field={kind} expected={query} actual={edit.Text}");
            return await Require(edit.Text == query, kind + "-query");
        }
    }
}

public partial class DealOrForceGame
{
    internal Button VerificationFormationTab => _dossierTabButtons.TryGetValue("Formables", out var tab) ? tab : null;
    internal bool VerificationNormalFormationList => _dossierScreen == "Decisions" && _dossierTab == "Formables" &&
        !_showAllFormables && !_peacefulFormablesOnly && string.IsNullOrEmpty(_formationConfirmation);
}
