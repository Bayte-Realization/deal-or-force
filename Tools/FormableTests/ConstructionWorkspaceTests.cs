using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;

static class ConstructionWorkspaceTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL construction-workspace: " + label);
        Console.WriteLine("PASS construction-workspace: " + label);
    }

    [TestSuite("--construction-workspace-only", Order = 2630, IncludeInDefaultRun = true,
        Description = "Sovereign Brass Construction Workspace, map-click placement wiring, EN/RU parity, and touch-safe hints.")]
    public static void Run()
    {
        var cards = ReadView("ShellConstructionCards");
        CheckViews(cards);
        CheckNavigation();
        CheckRegionalBuildings(cards);
        CheckTouchHint();
        CheckTranslations();
        CheckPausedCommands();
    }

    private static string DataRoot => GameDataLoader.DataFolder();
    private static string UiRoot => Path.GetFullPath(Path.Combine(DataRoot, "..", "Scripts", "ui"));

    private static string Read(string name) => File.ReadAllText(Path.Combine(UiRoot, name + ".cs"));

    private static string ReadView(string name)
    {
        var path = Path.Combine(UiRoot, "Shell", name + ".cs");
        Check(File.Exists(path) && File.Exists(path + ".uid"), $"{name}.cs and .cs.uid exist");
        return File.ReadAllText(path);
    }

    private static void ContainsAll(string text, string label, params string[] pieces)
    {
        var missing = pieces.Where(fragment => !text.Contains(fragment, StringComparison.Ordinal)).ToArray();
        if (missing.Length > 0) label += $" missing {string.Join(", ", missing)}";
        Check(missing.Length == 0, label);
    }

    private static void CheckViews(string cardsSrc)
    {
        var viewSrc = ReadView("ShellConstructionWorkspaceView");
        var headerSrc = Read("Shell/ShellEconomicHeader");
        Check(viewSrc.Contains("new ShellEconomicHeader(_ctx, parent, construction: true, RequestClose)", StringComparison.Ordinal) &&
              headerSrc.Contains("CloseShellConstructionWorkspace", StringComparison.Ordinal) &&
              headerSrc.Contains("CloseButton = AddClose(head, close)", StringComparison.Ordinal) &&
              headerSrc.Contains("close();", StringComparison.Ordinal) &&
              !headerSrc.Contains("new Color(", StringComparison.Ordinal),
            "The construction header connects its own close action and uses theme colours");
        Check(!viewSrc.Contains("new Color(", StringComparison.Ordinal) && !cardsSrc.Contains("new Color(", StringComparison.Ordinal),
            "ShellConstructionWorkspaceView and ShellConstructionCards have zero raw new Color(");
        ContainsAll(viewSrc, "ShellConstructionWorkspaceView implements Sovereign Brass layout, controls, scrolls, and map placement CTA",
            "ZIndex = 25",
            "plate_brass_9s",
            "ChromePlateArt.AttachSurfaceTexture(_panel, \"linen\", 0.30f)",
            "ShellConstructionRegionSelect",
            "ShellConstructionSearch",
            "ShellConstructionCatalogScroll",
            "ShellConstructionQueueScroll",
            "_ctx.BeginConstructionPlacement?.Invoke(kind)");
        ContainsAll(cardsSrc, "ShellConstructionCards implements building cards, queue cards, refusal checks, and action buttons",
            "ShellBuildCard_",
            "ShellPlaceOnMap_",
            "ShellBuildOne_",
            "ShellBuildThree_",
            "ShellDemolishOne_",
            "ShellCancelConstruction_",
            "ConstructionAdmission.Refusal",
            "ConstructionQueue.Describe",
            "ConstructionQueue.When");
    }

    private static void CheckNavigation()
    {
        var ecoSrc = Read("Shell/ShellEconomyWorkspaceView");
        Check(ecoSrc.Contains("\"shell.tab_build\", () => { Close(); _ctx.OpenConstruction?.Invoke(); }", StringComparison.Ordinal),
            "ShellEconomyWorkspaceView routes shell.tab_build to _ctx.OpenConstruction");
        Check(!ecoSrc.Contains("\"shell.tab_build\", () => { Close(); _ctx.OpenScreen?.Invoke(\"State Affairs\"); }", StringComparison.Ordinal),
            "ShellEconomyWorkspaceView no longer dumps shell.tab_build into State Affairs");

        var commands = Read("NewShellConstructionUI");
        var ctxSrc = Read("Shell/ShellContext");
        var orchSrc = Read("Shell/ShellOrchestrator");
        var newShellSrc = Read("Shell/NewShellUI") + "\n" + commands;
        var campShellSrc = Read("CampaignShellUI");
        var placeSrc = Read("ConstructionPlacementUI") + "\n" + commands;
        ContainsAll(ctxSrc, "ShellContext exposes construction workspace delegates",
            "OpenConstruction",
            "BeginConstructionPlacement",
            "QueueConstructionInState",
            "DemolishBuildingInState",
            "CancelConstruction",
            "PreviewBuildingEffects");
        ContainsAll(orchSrc, "ShellOrchestrator owns, lays out, and refreshes ConstructionWorkspace",
            "ConstructionWorkspace",
            "PendingView.Construction");
        ContainsAll(newShellSrc, "NewShellUI wires construction workspace lifecycle, immediate commands, and overlay raising",
            "IsNewShellConstructionOpen",
            "OpenNewShellConstructionWorkspace",
            "CloseNewShellConstructionWorkspace",
            "QueueConstructionInState",
            "DemolishBuildingInState",
            "RaiseOverlayAboveNewShell",
            "CommitImmediateCampaignWrite");
        Check(campShellSrc.Contains("TryOpenNewShellEconomyTab(tab)", StringComparison.Ordinal),
            "CampaignShellUI routes OpenEconomyTab(\"Construction\") to OpenNewShellConstructionWorkspace in NewShell");
        ContainsAll(placeSrc, "ConstructionPlacementUI raises above NewShell, returns to ConstructionWorkspace, and uses touch-safe copy",
            "RaiseOverlayAboveNewShell(panel)",
            "OpenConstructionWorkspaceOrLegacy()",
            "Loc.Get(\"site.tap\")",
            "Loc.Get(\"site.compare\")",
            "Loc.Get(\"site.confirm\"), ConfirmSite",
            "ConstructionPlacementIdlePreview()",
            "\"site.queued\"",
            "shell.ws.build.place_tap_to_build");
    }

    private static void CheckRegionalBuildings(string cardsSrc)
    {
        var regBuildSrc = Read("Shell/ShellRegionBuildTabView");
        ContainsAll(regBuildSrc, "Region build tab supports every building, shows refusals, opens full construction and commits orders",
            "BuildingCatalog.All", "ConstructionAdmission.Refusal", "ctx.OpenConstruction?.Invoke()", "ImmediateCampaignCommands.Commit");
        Check(!regBuildSrc.Contains("QuickBuildKinds", StringComparison.Ordinal) &&
              !regBuildSrc.Contains("new Color(", StringComparison.Ordinal),
            "Regional construction uses the full catalogue and theme colours");

        var classicBuild = Read("RegionBuildListUI");
        Check(regBuildSrc.Contains("jobs.Brief", StringComparison.Ordinal) &&
              regBuildSrc.Contains("works.staff.free", StringComparison.Ordinal) &&
              cardsSrc.Contains("ConstructionRoiHelper.Standing", StringComparison.Ordinal) &&
              classicBuild.Contains("ConstructionRoiHelper.Jobs", StringComparison.Ordinal) &&
              !classicBuild.Contains("player.EmployedShare", StringComparison.Ordinal),
            "Regional construction lists show local staffing before purchase without relying on hover or national employment");
    }

    private static void CheckTouchHint()
    {
        var supportSrc = Read("SupportScreenUI");
        const string supportTouchKey = "On the map: tap a formation to select · long-press or use Order mode to move";
        Check(supportSrc.Contains($"Tr(\"{supportTouchKey}\")", StringComparison.Ordinal),
            "SupportScreenUI wraps touch map hint in Tr(...)");
        using var mobEnDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(DataRoot, "localization", "english", "zz_449_mobile_orders_ux.json")));
        using var mobRuDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(DataRoot, "localization", "russian", "zz_449_mobile_orders_ux.json")));
        Check(mobEnDoc.RootElement.TryGetProperty(supportTouchKey, out var enSup) && !string.IsNullOrWhiteSpace(enSup.GetString()) &&
              mobRuDoc.RootElement.TryGetProperty(supportTouchKey, out var ruSup) && !string.IsNullOrWhiteSpace(ruSup.GetString()) &&
              !string.Equals(enSup.GetString(), ruSup.GetString(), StringComparison.Ordinal),
            "zz_449_mobile_orders_ux.json provides distinct EN and RU translations for SupportScreenUI touch hint");
    }

    private static void CheckTranslations()
    {
        var enPath = Path.Combine(DataRoot, "localization", "english", "zz_452_construction_workspace.json");
        var ruPath = Path.Combine(DataRoot, "localization", "russian", "zz_452_construction_workspace.json");
        Check(File.Exists(enPath) && File.Exists(ruPath), "EN and RU zz_452_construction_workspace.json exist");
        Check(!HasUtf8Bom(enPath) && !HasUtf8Bom(ruPath), "zz_452_construction_workspace.json files are UTF-8 without BOM");

        using var enDoc = JsonDocument.Parse(File.ReadAllText(enPath));
        using var ruDoc = JsonDocument.Parse(File.ReadAllText(ruPath));
        var enMap = enDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal);
        var ruMap = ruDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal);
        Check(enMap.Count >= 35 && enMap.Count == ruMap.Count,
            $"EN ({enMap.Count}) and RU ({ruMap.Count}) zz_452_construction_workspace.json have identical key counts");

        CheckEntries(enMap, ruMap);
        CheckUniqueKeys(enMap.Keys);
    }

    private static void CheckEntries(Dictionary<string, string> enMap, Dictionary<string, string> ruMap)
    {
        var phRx = new Regex(@"\{(\d+)(?::[^}]+)?\}", RegexOptions.Compiled);
        var pcWordRx = new Regex(@"\b(hover|right-click|escape|pointer|click|лкм|пкм|наведите|курсор|клик)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        foreach (var (k, enVal) in enMap)
        {
            Check(k.StartsWith("shell.ws.build.", StringComparison.Ordinal), $"key '{k}' uses shell.ws.build.* namespace");
            Check(!string.IsNullOrWhiteSpace(enVal), $"EN key '{k}' non-empty");
            Check(ruMap.TryGetValue(k, out var ruVal) && !string.IsNullOrWhiteSpace(ruVal), $"RU key '{k}' non-empty");
            if (Regex.IsMatch(enVal, "[A-Za-z]"))
                Check(!string.Equals(enVal, ruVal, StringComparison.Ordinal), $"RU key '{k}' translated distinctly");
            var enPh = phRx.Matches(enVal).Select(m => m.Groups[1].Value).OrderBy(x => x).ToArray();
            var ruPh = phRx.Matches(ruVal).Select(m => m.Groups[1].Value).OrderBy(x => x).ToArray();
            Check(enPh.SequenceEqual(ruPh), $"placeholder parity matches for '{k}'");
            if (k.Contains("touch", StringComparison.OrdinalIgnoreCase))
            {
                Check(!pcWordRx.IsMatch(enVal), $"EN touch key '{k}' has zero PC control words");
                Check(!pcWordRx.IsMatch(ruVal), $"RU touch key '{k}' has zero PC control words");
            }
        }
    }

    private static void CheckUniqueKeys(IEnumerable<string> keys)
    {
        foreach (var lang in new[] { "english", "russian" })
        {
            var seenElsewhere = KeysOutsideWorkshop(Path.Combine(DataRoot, "localization", lang));
            var collisions = keys.Where(seenElsewhere.Contains).ToArray();
            Check(collisions.Length == 0, $"{lang} zz_452_construction_workspace.json has zero collisions ({string.Join(", ", collisions)})");
        }
    }

    private static HashSet<string> KeysOutsideWorkshop(string folder)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (string.Equals(Path.GetFileName(file), "zz_452_construction_workspace.json", StringComparison.OrdinalIgnoreCase))
                continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(file), GameDataLoader.ForgivingJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                keys.UnionWith(doc.RootElement.EnumerateObject().Select(p => p.Name));
        }
        return keys;
    }

    private static void CheckPausedCommands()
    {
        var campaign = new Campaign(20261127) { IsPaused = true };
        var player = new Nation { Id = 0, Tag = "BLD", MapIndex = 11, IsHuman = true, Treasury = 100f, Gdp = 100f, Population = 1_000_000 };
        var state = new ScenarioState { Id = "bld_state", MapIndex = 101, NationId = player.Tag, NationMapIndex = player.MapIndex, Population = 1_000_000 };
        state.Buildings[BuildingKind.CivilianIndustry] = 1;
        campaign.Nations.Add(player);
        campaign.States.Add(state);
        campaign.SetPlayer(player.Id);
        var fp0 = CampaignFingerprint.Of(campaign);
        var beforeQueue = campaign.Construction.Count(p => p.NationId == player.Id);

        var refusal = ConstructionAdmission.Refusal(campaign, player, state, BuildingKind.CivilianIndustry);
        _ = ConstructionQueue.Schedule(campaign, player);
        _ = ConstructionCost.Of(campaign, player, BuildingKind.CivilianIndustry);
        Check(refusal.Length == 0 && CampaignFingerprint.Of(campaign) == fp0,
            $"fresh paused state admits CivilianIndustry without mutating fingerprint ({refusal})");

        campaign.Commands.Enqueue(new QueueConstructionCommand { IssuerId = player.Id, StateMapIndex = state.MapIndex, Building = BuildingKind.CivilianIndustry });
        campaign.Commands.ApplyAll(campaign);
        var afterQueue = campaign.Construction.Count(p => p.NationId == player.Id);
        Check(afterQueue == beforeQueue + 1, $"paused QueueConstructionCommand queues immediately (before={beforeQueue}, after={afterQueue})");

        var projectId = campaign.Construction.Last(p => p.NationId == player.Id).Id;
        campaign.Commands.Enqueue(new CancelConstructionCommand { IssuerId = player.Id, ProjectId = projectId });
        campaign.Commands.ApplyAll(campaign);
        Check(campaign.Construction.Count(p => p.NationId == player.Id) == beforeQueue,
            "paused CancelConstructionCommand removes queued project immediately");

        var treasuryBeforeDemolish = player.Treasury;
        campaign.Commands.Enqueue(new DemolishBuildingCommand { IssuerId = player.Id, StateMapIndex = state.MapIndex, Building = BuildingKind.CivilianIndustry });
        campaign.Commands.ApplyAll(campaign);
        Check(state.Buildings.GetValueOrDefault(BuildingKind.CivilianIndustry) == 0 && player.Treasury > treasuryBeforeDemolish,
            "paused DemolishBuildingCommand demolishes standing building and refunds scrap immediately");
    }

    private static bool HasUtf8Bom(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
    }
}
