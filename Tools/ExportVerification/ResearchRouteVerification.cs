using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyResearchRoute(DealOrForceGame game)
    {
        if (OS.GetCmdlineUserArgs().Contains("--verify-era-journal"))
        {
            await VerifyEraJournal(game);
            return;
        }
        var c = game.VerificationWorld; c.IsPaused = true;
        game.VerificationSelectPlayerCountry();
        var n = c.Player;
        // Fixture in this throwaway process only; no user save or preference is written.
        n.Technologies.Clear(); n.ResearchProgress.Clear(); n.CurrentResearch = "";
        n.ResearchProgress["industrial_automation"] = 17;
        game.Call("OpenScreen", "Research");
        game.VerificationInspectResearch("industrial_automation");
        GD.Print("[verify] applying explicit research command on pause");
        (game.FindChild("StartResearch", true, false) as Button).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(.2);
        Check(n.CurrentResearch == "industrial_automation" && c.IsPaused && n.ResearchProgress["industrial_automation"] == 17,
            "explicit research command starts immediately on pause and preserves investment");
        Check((game.FindChild("StartResearch", true, false) as Button).Disabled, "active project is not offered as another start");
        // End the command fixture before the four read-only screen comparisons.
        n.CurrentResearch = "";
        var before = CampaignFingerprint.Of(c); var rng = c.Random.State;
        foreach (var language in new[] { "english", "russian" })
        foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
        {
            Loc.Language = language; GetTree().Root.Size = size; game.Call("RefreshLocalisedText");
            game.Call("OpenScreen", "Research");
            game.VerificationInspectResearch("fusion_power"); await Wait(.3);
            CheckFits(game.FindChild("ResearchPanel", true, false) as Control, "research route " + language + " " + size.X);
            foreach (var id in new[] { "ResearchZoomIn", "ResearchZoomOut", "ResearchZoomReset", "ResearchZoomLabel" })
                Check(ResearchNodes(game.VerificationResearchLayer).Count(node => node.Name == id) == 1, "only one zoom control exists: " + id);
            var search = game.FindChild("ResearchSearch", true, false) as LineEdit;
            CheckFits(search, "research search " + size.X);
            Check(search.Size.X > 150, "search field retains usable width");
            Check(!(game.FindChild("ResearchZoomIn", true, false) as Control).IsVisibleInTree(), "catalogue does not retain orphan graph zoom controls");
            var start = game.FindChild("StartResearch", true, false) as Button;
            Check(start.Disabled, "locked goal cannot bypass prerequisites");
            var path = ResearchRoute.Build(TechnologyCatalog.All, n, "fusion_power");
            var estimate = ResearchRoute.Price(path, n, t => ResearchSystem.CostFor(c, n, t), ResearchSystem.WeeklyPoints(c, n));
            var summary = game.FindChild("ResearchRouteSummary", true, false) as Label;
            Check(summary.Text.Contains(estimate.RemainingPoints.ToString("0.0")) && summary.Text.Contains(path.Steps.Length.ToString()),
                "route displays today's total after partial investment");
            var next = game.FindChild("ResearchRouteNext", true, false) as Button;
            (game.FindChild("ResearchDetailsScroll", true, false) as ScrollContainer).EnsureControlVisible(next);
            await Wait(.2);
            Check(next.IsVisibleInTree() && !next.Disabled, "next prerequisite is reachable");
            CheckFits(next, "next prerequisite " + size.X);
            await Capture("research-route-" + language + "-" + size.X);
            next.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.2);
            Check(game.VerificationResearchSelected == "industrial_automation" && n.CurrentResearch.Length == 0,
                "route navigation inspects the ready project without starting it");
            Check(!(game.FindChild("StartResearch", true, false) as Button).Disabled, "ready prerequisite exposes the explicit start action");
            search.Text = Loc.Get("Organisation recovery"); await Wait(.2);
            Check(ResearchWorkspace.Browse(TechnologyCatalog.All, n, "", ResearchWorkspace.Filter.All, search.Text, key => Loc.Get(key)).Length > 0,
                "translated modifier search finds a real discovery");
            search.Text = "";
            (game.FindChild("ResearchDependencyView", true, false) as Button).EmitSignal(BaseButton.SignalName.Pressed);
            game.VerificationInspectResearch("fusion_power"); await Wait(.3);
            var zoom = game.FindChild("ResearchZoomIn", true, false) as Button;
            Check(zoom.IsVisibleInTree(), "dependency view exposes the single zoom toolbar");
            CheckFits(zoom, "research graph zoom " + size.X);
            var percent = (game.FindChild("ResearchZoomLabel", true, false) as Label).Text;
            zoom.EmitSignal(BaseButton.SignalName.Pressed); await Wait(.1);
            Check((game.FindChild("ResearchZoomLabel", true, false) as Label).Text != percent, "zoom action changes actual graph scale");
            (game.FindChild("ResearchShowPath", true, false) as Button).EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.3);
            Check(ResearchNodes(game.VerificationResearchLayer).OfType<Button>().Count(b => b.Name.ToString().StartsWith("Technology_")) ==
                ResearchWorkspace.DependencyPath(TechnologyCatalog.All, "fusion_power").Count,
                "path view removes unrelated discoveries while retaining shared prerequisites");
            var graph = game.FindChild("ResearchTreeScroll", true, false) as ScrollContainer;
            Check(ResearchNodes(game.VerificationResearchLayer).OfType<Button>().Where(b => b.Name.ToString().StartsWith("Technology_")).All(b =>
                graph.GetGlobalRect().Encloses(b.GetGlobalRect())), "focused base route fits without hiding its goal at the right edge");
            await Capture("research-graph-" + language + "-" + size.X);
            (game.FindChild("ResearchCatalogueView", true, false) as Button).EmitSignal(BaseButton.SignalName.Pressed);
            Check(CampaignFingerprint.Of(c) == before && c.Random.State == rng, "research inspection and navigation leave campaign and RNG untouched");
        }
        game.Call("CloseResearchScreen");
    }

    // Explicit, isolated probe. Load the actual 1986 bookmark, then exercise the
    // three outcomes of one weekly check without simulating nineteen years.
    private async Task VerifyEraJournal(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments || DisplayServer.GetName() == "headless" ||
            string.IsNullOrWhiteSpace(_captureDirectory))
            throw new InvalidOperationException("Era journal verification needs an isolated profile, rendering and --verify-build-output.");
        const string project = "digital_education";
        var languageBefore = Loc.Language;
        var root = GetTree().Root;
        var sizeBefore = root.Size;
        var modeBefore = root.Mode;
        T Find<T>(string name) where T : Control => game.FindChild(name, true, false) as T
            ?? throw new InvalidOperationException("Missing control " + name);
        game.VerificationOpenScenarioLibrary("1986");
        await Wait(.6);
        if (!await game.VerificationLoadScenario("1986")) throw new InvalidOperationException("Cannot load 1986.");
        await Wait(1);
        if (!game.VerificationPickScenarioNation("POL")) throw new InvalidOperationException("No Polish seat.");
        game.VerificationBeginPicked();
        await Wait(.5);
        game.VerificationPause();
        await Wait(.5);
        var world = game.VerificationWorld;
        var player = world.Player;
        Check(world.ScenarioId == "1986" && world.HistoricalEra?.Id == "late_cold_war" &&
            player?.Tag == "POL" && world.IsPaused, "1986 campaign loaded on the Polish seat");
        try
        {
            root.Mode = Window.ModeEnum.Windowed;
            await Wait(.25);
            foreach (string mode in new[] { "natural", "deadline", "free" })
            {
                world.AccessGate.EnterWrite();
                try
                {
                    world.Date = new GameDate(2005, 1, 1);
                    typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(world, 6937L * 24);
                    world.HistoricalEra = LateModernEra.Restore(world,
                        new Simulation.Eras.EraClock(0, -1, -1, 0, 0), mode == "free");
                    foreach (var n in world.Nations)
                    {
                        n.Literacy = mode == "natural" ? .9f : .2f;
                        n.Technologies.RemoveAll(id => string.Equals(id, project, StringComparison.OrdinalIgnoreCase));
                    }
                    player.CurrentResearch = "";
                    player.ResearchProgress[project] = 17;
                    player.Technologies.RemoveAll(id => string.Equals(id, "digital_government", StringComparison.OrdinalIgnoreCase));
                    foreach (var relation in world.Relations.Values) relation.TradeAgreement = false;
                    if (mode == "natural")
                        foreach (var n in world.Nations)
                            if (n.Id != player.Id && n.Population > 0 && !n.Landless && n.Movement is null)
                                CampaignDiplomacy.Get(world, player.Id, n.Id).TradeAgreement = true;
                    LateModernEra.Tick(world);
                }
                finally { world.AccessGate.ExitWrite(); }

                var era = world.HistoricalEra;
                Check(mode == "free" ? era.Id == "late_cold_war" && era.SignalsMet == 0 :
                    era.Id == "globalisation" && era.ForcedCount == (mode == "deadline" ? 1 : 0),
                    "actual weekly era outcome " + mode);
                var fingerprint = CampaignFingerprint.Of(world);
                var random = world.Random.State;
                foreach (var language in new[] { "english", "russian" })
                foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
                {
                    Loc.Language = language;
                    root.Size = size;
                    await Wait(.15);
                    game.Call("RefreshLocalisedText");
                    game.Call("OpenScreen", "Research");
                    await Wait(.25);
                    var tab = Find<Button>("ResearchEraView");
                    Check(tab.IsVisibleInTree() && !tab.Disabled, "era journal tab available");
                    CheckFits(tab, "era tab " + size.X);
                    tab.EmitSignal(BaseButton.SignalName.Pressed);
                    await Wait(.35);
                    var scroll = Find<ScrollContainer>("ResearchEraScroll");
                    var reason = Find<Label>("ResearchEraReason");
                    var expected = era.JournalFor(world, player).First();
                    var country = Find<Label>("ResearchEraCountry0");
                    Check(country.Text == expected.Country && !country.Text.Contains("era.story.") &&
                        country.GetGlobalRect().Position.Y >= reason.GetGlobalRect().End.Y - 1 &&
                        country.GetLineCount() <= country.GetVisibleLineCount(),
                        "local research follows the world cause " + language + " " + size.X);
                    Check(scroll.IsVisibleInTree() && reason.IsVisibleInTree() && reason.Text == expected.Reason &&
                        expected.Completed == (mode != "free"), "era reason " + mode + " " + language);
                    if (mode == "natural")
                        Check(reason.Text.Contains(Loc.Get("era.log.cause_trade")) &&
                            reason.Text.Contains(Loc.Get("era.log.cause_literacy")) &&
                            !reason.Text.Contains(Loc.Get("era.log.cause_adoption")) &&
                            reason.Text.Contains(Loc.Get(TechnologyCatalog.Of(project).Name)),
                            "actual causes without implying the world learned the project");
                    if (mode == "deadline")
                        Check(reason.Text == Loc.Format("era.log.forced", world.Date.Display(world.Calendar), 2005, 0, 2),
                            "calendar is the reason when no sign is met");
                    CheckFits(scroll, "era journal " + size.X);
                    CheckFits(reason, "era decision " + size.X);
                    var visible = ResearchNodes(scroll).OfType<Label>().Where(l => l.IsVisibleInTree())
                        .Select(l => l.Text).ToArray();
                    Check(visible.Any(s => s.Contains("2005")) && visible.All(s => !s.Contains("era.log.") &&
                        !s.Contains("{0}")) && expected.Evidence.All(line => visible.Contains(line)),
                        "dates and evidence in the player's language");
                    await CaptureAtSize($"era-journal-{mode}-{language}-{size.X}", size);
                    // On the narrow layout also exercise the next chapter:
                    // digital government needs the same locally missing step.
                    int chapter = mode == "natural" && size.X == 1280 ? 1 : 0;
                    var entry = era.JournalFor(world, player)[chapter];
                    var link = ResearchNodes(Find<Control>("EraChapter" + chapter)).OfType<Button>().Single();
                    Check(entry.ProjectId == project && link.Text == entry.ProjectLabel &&
                        ResearchWorkspace.CanStart(world, player, TechnologyCatalog.Of(project)) &&
                        (chapter == 0 || !ResearchWorkspace.CanStart(world, player, TechnologyCatalog.Of("digital_government"))),
                        "the offered step is available to this player");
                    scroll.EnsureControlVisible(link);
                    await Wait(.15);
                    Check(link.IsVisibleInTree() && !link.Disabled, "journal offers the unlearned project");
                    CheckFits(link, "era project link");
                    if (mode == "natural" && size.X == 1280)
                    {
                        await VerifyEraGovernment(game, link, scroll, language, size);
                        link = ResearchNodes(Find<Control>("EraChapter" + chapter)).OfType<Button>().Single();
                        scroll.EnsureControlVisible(link);
                        await Wait(.15);
                    }
                    link.EmitSignal(BaseButton.SignalName.Pressed);
                    await Wait(.25);
                    Check(game.VerificationResearchSelected == project && !player.HasTechnology(project) &&
                        player.CurrentResearch.Length == 0 && player.ResearchProgress[project] == 17 && !scroll.Visible &&
                        !Find<Button>("StartResearch").Disabled && Find<Control>("ResearchDetailsScroll").IsVisibleInTree(),
                        "opening an available project preserves investment without starting or granting it");
                    if (mode == "natural" && size.X == 1280) await CaptureAtSize($"era-project-{language}-{size.X}", size);
                    game.Call("CloseResearchScreen");
                    Check(fingerprint == CampaignFingerprint.Of(world) && random == world.Random.State,
                        "journal leaves campaign and RNG unchanged");
                }
            }
        }
        finally
        {
            Loc.Language = languageBefore;
            root.Size = sizeBefore;
            root.Mode = modeBefore;
        }
    }

    private async Task VerifyEraGovernment(DealOrForceGame game, Button oldLink, ScrollContainer scroll,
        string language, Vector2I size)
    {
        // A modded condition can change during the same paused week. Keep the
        // prerequisite itself legal throughout, so checking just the link would fail.
        var world = game.VerificationWorld;
        var player = world.Player;
        var target = TechnologyCatalog.Of("digital_government");
        var first = TechnologyCatalog.Of("digital_education");
        var priorGovernment = player.Government;
        var priorRule = target.Gate;
        var before = CampaignFingerprint.Of(world);
        var random = world.Random.State;
        var historical = ((Label)game.FindChild("ResearchEraReason", true, false)).Text;
        var errors = new List<string>();
        using var conditions = System.Text.Json.JsonDocument.Parse("""{"governments":["parliamentary_republic"]}""");
        var gate = new AvailabilityRule
        {
            RequiresTechnologies = new[] { first.Id },
            Trigger = ScriptedTrigger.Parse(conditions.RootElement, "era verification", errors)
        };
        void SetRule(string government, AvailabilityRule rule)
        {
            world.AccessGate.EnterWrite();
            try { player.Government = government; target.Gate = rule; }
            finally { world.AccessGate.ExitWrite(); }
        }
        try
        {
            SetRule("absolute_monarchy", gate);
            Check(errors.Count == 0 && ResearchWorkspace.CanStart(world, player, first),
                language + " the prerequisite itself remains available");
            oldLink.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.2);
            var chapter = game.FindChild("EraChapter1", true, false);
            var note = chapter?.FindChild("ResearchEraCountry1", true, false) as Label;
            Check(scroll.IsVisibleInTree() && note?.Text == Loc.Format("era.story.government", player.DisplayName,
                    Loc.Get(target.Name)) && !ResearchNodes(chapter).OfType<Button>().Any() &&
                ((Label)game.FindChild("ResearchEraReason", true, false)).Text == historical,
                language + " a closed route rejects the old button without rewriting the world event");
            if (note is null || !scroll.IsVisibleInTree()) return;
            scroll.EnsureControlVisible(note);
            await Wait(.18);
            CheckFits(note, "form of government " + language);
            await CaptureAtSize($"era-government-{language}-{size.X}", size);
            SetRule("parliamentary_republic", gate);
            game.Call("RefreshResearchScreen");
            await Wait(.25);
            var renewed = game.FindChild("EraChapter1", true, false);
            Check(ResearchNodes(renewed).OfType<Button>().SingleOrDefault()?.Text ==
                Loc.Format("era.log.step", Loc.Get(first.Name)) && !player.HasTechnology(first.Id) &&
                !player.HasTechnology(target.Id) && player.CurrentResearch.Length == 0 &&
                player.ResearchProgress[first.Id] == 17, language + " route returns in the same week without a grant");
        }
        finally
        {
            SetRule(priorGovernment, priorRule);
            game.Call("RefreshResearchScreen");
            await Wait(.2);
        }
        Check(before == CampaignFingerprint.Of(world) && random == world.Random.State,
            language + " restoring the cabinet leaves the campaign and RNG intact");
    }

    private static IEnumerable<Node> ResearchNodes(Node root)
    {
        var pending = new Stack<Node>(); pending.Push(root);
        for (var visited = 0; visited < 4096 && pending.TryPop(out var node); visited++)
        {
            yield return node;
            foreach (var child in node.GetChildren()) pending.Push(child);
        }
    }
}

public partial class DealOrForceGame
{
    internal void VerificationInspectResearch(string id) => SelectResearchTechnology(id, true);
    internal string VerificationResearchSelected => _researchSelected;
    internal Control VerificationResearchLayer
    {
        get
        {
            EnsureScreen("research", BuildResearchScreen);
            return _researchLayer;
        }
    }
}
