// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ExportVerification
{
    private sealed record BootWorld(string Scenario, string Map, string Nation, long Hours, int Armies,
        int Wars, ushort[] Owners, ushort[] Controllers);

    private static BootWorld MakeBootWorld(string root, string map, string scenario, MenuIntent intent)
    {
        if (!Directory.Exists(root) || Directory.EnumerateFiles(root).Any())
            throw new InvalidOperationException("The restore probe requires an empty archive.");
        using var scope = new ScenarioCatalogScope();
        if (!MapCatalog.SetActiveMap(map)) throw new InvalidOperationException("Map unavailable");
        var campaign = ScenarioLibrary.Create(ScenarioLibrary.Find(scenario), 730);
        if (!ScenarioWorldCheck.AttachMap(campaign, out var error)) throw new InvalidOperationException(error);
        campaign.ConfigureSinglePlayer(campaign.NationByTag("FRA").Id);
        campaign.Defines.SaveTextFormat = false;
        int days = scenario == "1986" ? 13 : 7;
        if (ScenarioWorldCheck.Run(campaign, days) is { } problem) throw new InvalidOperationException(problem);
        campaign.IsPaused = true;
        var proof = new BootWorld(campaign.ScenarioId, campaign.MapId, campaign.Player.Tag, campaign.ElapsedHours,
            campaign.Armies.Count, campaign.Wars.Count(w => !w.Ended), campaign.ProvinceMap.ProvinceToNation.ToArray(),
            campaign.ProvinceController.ToArray());
        SaveSystem.Save(root, "arrival", campaign, "");
        if (intent != MenuIntent.LoadLatest)
        {
            campaign.ConfigureSinglePlayer(campaign.NationByTag("JPN").Id);
            SaveSystem.Save(root, intent == MenuIntent.LoadPrevious ? "arrival" : "another", campaign, "");
        }
        return proof;
    }

    private async Task VerifyRestorePath(MainMenuScene menu)
    {
        await ConfigureVerificationWindow();
        Loc.Language = OS.GetEnvironment("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        SettingsCatalog.Store("language", Loc.Language);
        menu.VerificationArchiveLanguage();
        var scenario = OS.GetEnvironment("DOF_BOOT_WORLD");
        if (scenario is not ("1986" or "1986_neutral" or "2024" or "2024_neutral" or "1854" or "1619"))
            throw new InvalidOperationException("Expected a shipped scenario");
        var map = OS.GetEnvironment("DOF_BOOT_MAP");
        if (map is not (MapCatalog.CompactId or MapCatalog.StandardId or MapCatalog.TacticalId))
            throw new InvalidOperationException("Expected a shipped map");
        var action = OS.GetEnvironment("DOF_BOOT_ACTION");
        var intent = action switch
        {
            "latest" => MenuIntent.LoadLatest,
            "previous" or "rejected" or "truncated" => MenuIntent.LoadPrevious,
            "current" => MenuIntent.LoadSlot,
            _ => throw new InvalidOperationException("Unknown archive action")
        };
        var root = DealOrForceGame.ResolveSaveRoot();
        var isolated = Path.GetFullPath(OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS"));
        var relative = Path.GetRelativePath(isolated, Path.GetFullPath(root));
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathFullyQualified(relative))
            throw new InvalidOperationException("Expected a private archive.");
        var preference = map == MapCatalog.CompactId ? MapCatalog.StandardId : MapCatalog.CompactId;
        SettingsCatalog.Store("map_pack", preference);
        var proof = await Task.Run(() => MakeBootWorld(root, map, scenario, intent));
        Check(proof.Map == map && proof.Scenario == scenario && proof.Nation == "FRA", "fixture has its own date, seat and map");
        await Wait(.15);
        var damaged = action is "rejected" or "truncated";
        if (damaged)
        {
            menu = await RejectDamagedArchive(menu, root, action == "truncated");
            if (menu is null) return;
        }
        var start = Time.GetTicksMsec();
        var allocated = GC.GetTotalAllocatedBytes();
        if (damaged) PressArchive(menu, "LoadArchiveVersion");
        else
        {
            MainMenuScene.WantedSlot = intent == MenuIntent.LoadLatest ? "" : "arrival";
            menu.VerificationLoadFromMenu(intent);
        }
        while (Time.GetTicksMsec() - start < 100_000)
        {
            if (GetTree().CurrentScene is DealOrForceGame candidate)
            {
                if (candidate.VerificationArchiveReady) break;
                if (candidate.FindChild("LoadingDismiss", true, false) is Button { Visible: true })
                {
                    await Capture("boot-rejected");
                    Check(false, "valid boot save rejected");
                    return;
                }
            }
            await Wait(.035);
        }
        if (GetTree().CurrentScene is not DealOrForceGame { VerificationArchiveReady: true } game)
        {
            Check(false, "a playable campaign appeared from the boot save");
            return;
        }
        var ms = Time.GetTicksMsec() - start;
        var bytes = GC.GetTotalAllocatedBytes() - allocated;
        var c = game.VerificationWorld;
        GD.Print($"RESTORE_PATH scenario={scenario} map={map} intent={intent} elapsed_ms={ms} alloc_bytes={bytes} hash={CampaignFingerprint.Of(c)}");
        Check(c.ScenarioId == proof.Scenario && c.MapId == map && MapCatalog.ActiveMapId == map &&
            c.Player.Tag == proof.Nation && c.ElapsedHours == proof.Hours, "correct saved map, country, bookmark and hour");
        Check(c.Armies.Count == proof.Armies && c.Wars.Count(w => !w.Ended) == proof.Wars &&
            c.ProvinceMap.ProvinceToNation.SequenceEqual(proof.Owners) && c.ProvinceController.SequenceEqual(proof.Controllers),
            "all owners, garrisons, army count and active wars survived boot");
        Check(c.IsPaused && MainMenuScene.Wanted == MenuIntent.None && MainMenuScene.WantedSlot == "",
            "standalone restore completes once and consumes the menu request");
        Check(SettingsCatalog.Chosen("map_pack") == preference,
            "restoring another map leaves the new-game preference intact");
        Check(!game.VerificationGlobe.LoadingInputBlocked && game.VerificationGlobe.IsMapPresentationReady,
            "the globe is ready and accepts input");
        var archive = game.VerificationOpenArchive();
        await Wait(.25);
        if (damaged)
        {
            PressArchive(archive, "PreviousSaves");
            await Wait(.2);
        }
        Check(archive.IsVisibleInTree() && ArchiveAction(archive, "LoadArchiveVersion").IsVisibleInTree(),
            "a live archive is reachable immediately");
        await Capture("boot-save-open");
    }

    // MakeBootWorld just created both versions in a private, initially empty archive.
    // Exercise both a file missing the end and one with intact metadata but a failed integrity check.
    private async Task<MainMenuScene> RejectDamagedArchive(MainMenuScene menu, string root, bool truncated)
    {
        var path = Path.Combine(root, "arrival.dofsave");
        using (var file = new FileStream(path, FileMode.Open, System.IO.FileAccess.ReadWrite))
        {
            if (truncated) file.SetLength(file.Length / 2);
            else
            {
                file.Position = 12; // DOF3 integrity field
                int firstByte = file.ReadByte();
                file.Position--;
                file.WriteByte((byte)(firstByte ^ 1));
            }
        }
        var interrupted = File.ReadAllBytes(path);
        var previous = File.ReadAllBytes(path + ".bak");
        Check(SaveSystem.List(root).Any(f => f.Slot == "arrival") == !truncated,
            "a truncated header is rejected before boot, a payload mismatch at load time");
        MainMenuScene.WantedSlot = "arrival";
        menu.VerificationLoadFromMenu(MenuIntent.LoadSlot);
        var until = Time.GetTicksMsec() + 50_000;
        while (Time.GetTicksMsec() < until)
        {
            if (GetTree().CurrentScene is DealOrForceGame game &&
                game.FindChild("LoadingDismiss", true, false) is Button { Visible: true } dismiss)
            {
                await Wait(.3);
                Check(!game.VerificationArchiveReady && dismiss.Text == Loc.Get("Return to main menu") &&
                    GetViewport().GetVisibleRect().Encloses(dismiss.GetGlobalRect()),
                    "failed boot offers a visible return to the menu, with no playable world behind it");
                var suggestion = ArchiveAction(game, "ReviewPreviousSave");
                var heading = game.FindChild("LoadingStage", true, false) as Label;
                var reason = Loc.Get(truncated ? "save.load.truncated" : "save.load.checksum");
                Check(heading?.Text == reason && game.FindChild("StageProgress", true, false) is ProgressBar { Visible: false },
                    "the stopped operation names the exact problem in the selected language");
                Check(suggestion.Text == Loc.Get("save.load.review") &&
                    GetViewport().GetVisibleRect().Encloses(suggestion.GetGlobalRect()),
                    "the player can inspect the backup before choosing a version");
                await Capture("boot-rejected");
                PressArchive(game, truncated ? "LoadingDismiss" : "ReviewPreviousSave");
                break;
            }
            await Wait(.08);
        }
        until = Time.GetTicksMsec() + 12_000;
        while (Time.GetTicksMsec() < until && GetTree().CurrentScene is not MainMenuScene) await Wait(.05);
        if (GetTree().CurrentScene is not MainMenuScene front || ReferenceEquals(front, menu))
        {
            Check(false, "returned from the rejected save to a working menu");
            return null;
        }
        await Wait(.5);
        Check(MainMenuScene.Wanted == MenuIntent.None && MainMenuScene.WantedSlot == "" &&
            interrupted.SequenceEqual(File.ReadAllBytes(path)) && previous.SequenceEqual(File.ReadAllBytes(path + ".bak")) &&
            Directory.EnumerateFiles(root, "*.dofsave").Count() == 1, "no pending restore, suspend save or implicit overwrite");
        if (truncated)
        {
            PressArchive(front, "CampaignArchive");
            await Wait(.3);
            PressArchive(front, "PreviousSaves");
            await Wait(.3);
        }
        Check(ArchiveAction(front, "LoadArchiveVersion").IsVisibleInTree(), "archive offers the intact version");
        await Capture("boot-retry-previous");
        return front;
    }
}

public partial class MainMenuScene
{
    internal void VerificationLoadFromMenu(MenuIntent intent) => Enter(intent);
}
