using DealOrForce.Simulation;
using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyPhoneFormations(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments || !Platform.GodotPlatformBridge.EmulatedPhone)
            throw new InvalidOperationException("The formation browser probe needs a rendered, isolated phone profile.");
        await ConfigureVerificationWindow();
        var world = game.VerificationWorld;
        var language = Loc.Language;
        var shell = SettingsCatalog.Chosen("ui_shell");
        game.VerificationPause();
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        var founder = world.NationByTag("BEL");
        Check(founder is not null, "the current map includes the Belgian founder");
        if (founder is null) return;
        world.AccessGate.EnterWrite();
        try
        {
            world.FinishStep();
            world.ConfigureSinglePlayer(founder.Id);
            world.IsPaused = true;
        }
        finally { world.AccessGate.ExitWrite(); }
        var previous = world.Commands.SubmitInterceptor;
        int orders = 0;
        world.Commands.SubmitInterceptor = command => { orders++; return true; };
        try
        {
            foreach (var layout in new[] { "new", "classic" })
            {
                game.ApplySettingChoice("ui_shell", layout);
                await Wait(.35);
                foreach (var lang in new[] { "russian", "english" })
                {
                    Loc.Language = lang;
                    game.Call("RefreshLocalisedText");
                    game.Call("OpenScreen", "Decisions");
                    await Wait(.32);
                    await PressRosterTarget(game.VerificationFormationTab, "formation projects", true);
                    await Wait(.25);
                    await CheckFormationBrowser(game, founder, layout, lang);
                    game.Call("CloseSidePanel");
                    await Wait(.2);
                }
            }
            Check(orders == 0, "browsing, inspecting the map and returning send no commands");
        }
        finally
        {
            game.Call("CloseSidePanel");
            world.Commands.SubmitInterceptor = previous;
            SettingsCatalog.Store("ui_shell", shell);
            Loc.Language = language;
        }
    }

    private async Task CheckFormationBrowser(DealOrForceGame game, Nation founder, string layout, string language)
    {
        const string id = "benelux_union";
        var world = game.VerificationWorld;
        var before = CampaignFingerprint.Of(world);
        string slug = layout + "-" + language + "-" + GetTree().Root.Size.X;
        T Find<T>(string name) where T : Control => game.FindChild(name, true, false) as T;
        var panel = Find<Control>("CampaignDossier");
        var list = Find<ScrollContainer>("FormationListScroll");
        var article = Find<ScrollContainer>("FormationDetailScroll");
        var search = Find<LineEdit>("FormationSearch");
        var all = Find<CheckButton>("FormationShowAll");
        var treaty = Find<CheckButton>("PeacefulFoundationsOnly");
        var back = Find<Button>("FormationBackToList");
        var date = Find<Control>(layout == "new" ? "ShellDatePlate" : "DatePlate");
        var mail = Find<Control>(layout == "new" ? "ShellBriefingMail" : "DatePlateDeals");
        bool mounted = panel?.IsVisibleInTree() == true && list?.IsVisibleInTree() == true && article is not null &&
            all is not null && treaty is not null && search is not null && back is not null;
        Check(mounted, slug + " mobile formation browser mounted");
        if (!mounted) return;
        var frame = panel.GetGlobalRect().Grow(1f);
        CheckFits(panel, slug + " formable nations");
        Check(date?.IsVisibleInTree() == true && mail?.IsVisibleInTree() == true &&
            !frame.Intersects(date.GetGlobalRect()) && !frame.Intersects(mail.GetGlobalRect()), slug + " leaves mail and clock accessible");
        foreach (var field in new Control[] { search, all, treaty })
            Check(field.IsVisibleInTree() && field.Size.Y >= 44 && frame.Encloses(field.GetGlobalRect()),
                $"{slug} touch filter {field.Name} fits {field.GetGlobalRect()}");
        Button[] Rows() => list.FindChildren("FormationChoice_*", "Button", true, false).OfType<Button>()
            .Where(item => item.IsVisibleInTree() && list.GetGlobalRect().Grow(1f).Encloses(item.GetGlobalRect()) &&
                frame.Encloses(item.GetGlobalRect())).OrderBy(item => item.GlobalPosition.Y).ToArray();
        void Search(string query)
        {
            search.Text = query;
            search.EmitSignal(LineEdit.SignalName.TextChanged, query);
        }
        bool Catalogue(bool treaties) => game.VerificationFormationIds.OrderBy(x => x)
            .SequenceEqual(FormableNations.AvailableIn(world).Where(d => !treaties || d.PeacefulAccession)
                .Select(d => d.Id).OrderBy(x => x));
        Check(game.VerificationFormationIds.Contains(id) && !all.ButtonPressed && !treaty.ButtonPressed,
            slug + " starts with the founder's applicable projects");
        await PressRosterTarget(all, "show all countries", true);
        await Wait(.2);
        var rows = Rows();
        Check(all.ButtonPressed && Catalogue(false), slug + " all projects match the scenario catalogue");
        Check(rows.Length >= 6 && rows.All(b => b.Size.Y >= 44) &&
            rows.Zip(rows.Skip(1), (a,b) => !a.GetGlobalRect().Intersects(b.GetGlobalRect())).All(ok => ok),
            $"{slug} complete project rows {rows.Length} in {list.GetGlobalRect()}");
        var controls = list.FindChildren("FormationChoice_*", "Button", true, false).Count;
        Check(controls <= Math.Ceiling(list.Size.Y / 48) + 4 && article.FindChildren("FormationDetail_*", "", true, false).Count == 0,
            $"{slug} {controls} row controls, no full cards before opening");
        foreach (var row in rows)
        {
            var name = row.FindChild("FormationRowTitle", true, false) as Label;
            var count = row.FindChild("FormationRowTerritory", true, false) as Label;
            Check(name is { Text.Length: > 0 } && count is { Text.Length: > 0 } &&
                name.Size.X > 120 && name.GetVisibleLineCount() >= name.GetLineCount() && name.GetVisibleLineCount() > 0 &&
                count.GetVisibleLineCount() > 0 && !name.GetGlobalRect().Intersects(count.GetGlobalRect()) &&
                row.GetGlobalRect().Grow(1).Encloses(name.GetGlobalRect()) && row.GetGlobalRect().Grow(1).Encloses(count.GetGlobalRect()),
                $"{slug} title '{name?.Text}' visible alongside '{count?.Text}'");
        }
        await Capture("formation-list-" + slug);
        if (rows.Length < 3) return;
        PressEventControl(game, rows[^2], -110);
        await Wait(.75);
        rows = Rows();
        Check(list.IsVisibleInTree() && list.ScrollVertical > 0 && !article.IsVisibleInTree() && rows.Length > 0,
            slug + " the list scrolls without opening a card");
        if (rows.Length == 0) return;
        var offset = list.ScrollVertical;
        var chosen = rows[rows.Length / 2];
        var project = chosen.Name.ToString()["FormationChoice_".Length..];
        await PressRosterTarget(chosen, "read the scrolled formation", true);
        Check(article.IsVisibleInTree() && !list.IsVisibleInTree() && Find<Control>("FormationDetail_" + project)?.IsVisibleInTree() == true &&
            article.FindChildren("FormationDetail_*", "", true, false).Count == 1, slug + " one tap opens exactly the chosen project");
        var definition = FormableNations.Find(world, project);
        if (definition is not null && !FormableNations.Eligible(world, founder, definition))
            Check(Find<Button>("FormNation_" + project) is null && Find<Label>("FormationHint")?.Text == Loc.Get("formation.touch.reference"),
                slug + " a foreign project has an explicit explanation and no false order");
        await PressRosterTarget(back, "back to the scrolled formation list", true);
        Check(all.ButtonPressed && Math.Abs(list.ScrollVertical - offset) <= 1 && list.IsVisibleInTree(),
            $"{slug} returns to the same offset {offset} -> {list.ScrollVertical}");
        await PressRosterTarget(treaty, "peaceful routes", true);
        Check(treaty.ButtonPressed && Catalogue(true), slug + " treaty routes use the catalogue's peaceful flag");
        var union = FormableNations.Find(world, id);
        Search(Loc.Get(union.Name));
        await Wait(.24);
        var rowHit = Find<Button>("FormationChoice_" + id);
        Check(rowHit?.IsVisibleInTree() == true && game.VerificationFormationIds.Contains(id) &&
            (rowHit.FindChild("FormationRowFlag", true, false) as TextureRect)?.Texture is not null,
            slug + " a localized name finds the real flag and formation");
        if (rowHit is null) return;
        await PressRosterTarget(rowHit, "open Benelux", true);
        var action = Find<Button>("FormNation_" + id);
        var map = Find<Button>("FormableOnMap_" + id);
        var progress = Find<ProgressBar>("FormationTerritory_" + id);
        var state = FormableNations.Evaluate(world, founder, union);
        Check(progress is not null && progress.MaxValue == state.Total && progress.Value == state.Owned &&
            action?.IsVisibleInTree() == true && action.Disabled == !state.CanForm && map?.IsVisibleInTree() == true,
            slug + " the actual territory and proclamation readiness are shown");
        if (action is null || map is null) return;
        Check(frame.Encloses(back.GetGlobalRect()) && frame.Encloses(action.GetGlobalRect()) && frame.Encloses(map.GetGlobalRect()) &&
            action.Size.Y >= 44 && back.Size.Y >= 44 && map.Size.Y >= 44 &&
            !back.GetGlobalRect().Intersects(map.GetGlobalRect()) && !action.GetGlobalRect().Intersects(map.GetGlobalRect()),
            slug + " map, return and proclamation have distinct reachable targets");
        await Capture("formation-detail-" + slug);
        await PressRosterTarget(map, "preview the territory", true);
        Check(game.VerificationFormationPreview == id, slug + " map preview belongs to the project");
        await PressRosterTarget(back, "leave the territory preview", true);
        Check(game.VerificationFormationPreview.Length == 0 && search.Text == Loc.Get(union.Name) && treaty.ButtonPressed,
            slug + " back clears the map preview and retains the search and route");
        Search("__no_such_project__");
        await Wait(.16);
        Check(Find<Label>("FormationListEmpty")?.IsVisibleInTree() == true && !article.IsVisibleInTree() &&
            Find<Button>("FormNation_" + id) is null, slug + " no stale command on an empty filter");
        game.Call("SelectDossierTab", "Opportunities");
        await Wait(.16);
        game.Call("AtlasOpenTab", "Formables", "FormNation_" + id);
        await Wait(.25);
        Check(Find<Button>("FormNation_" + id)?.IsVisibleInTree() == true && game.VerificationNormalFormationList,
            slug + " the atlas reaches its own project despite a previous no-match filter");
        await PressRosterTarget(Find<Button>("FormationBackToList"), "leave the atlas project", true);
        Check(CampaignFingerprint.Of(world) == before && world.IsPaused, slug + " inspection leaves the campaign unchanged");
    }
}

public partial class DealOrForceGame
{
    internal string[] VerificationFormationIds => _formationEntries.Select(entry => entry.Definition.Id).ToArray();
    internal string VerificationFormationPreview => _formableOnMap;
}
