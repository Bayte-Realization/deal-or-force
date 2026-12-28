// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // One disposable archive. Leave the last screen at the independent menu,
    // where a failed installation should take the player.
    private async Task VerifyLoadingRecovery(DealOrForceGame game)
    {
        var isolated = System.Environment.GetEnvironmentVariable("DOF_VERIFICATION_DOCUMENTS");
        if (!HasIsolatedDocuments || !Path.IsPathFullyQualified(isolated))
            throw new InvalidOperationException("Loading recovery needs a private documents root.");
        var root = Directory.CreateDirectory(Path.Combine(isolated, "loading-" + Guid.NewGuid().ToString("N"))).FullName;
        await ConfigureVerificationWindow();
        Loc.Language = OS.GetEnvironment("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        game.Call("RefreshLocalisedText");
        game.VerificationStartLoadingFixture(root);
        await Wait(.25);
        var original = game.VerificationWorld;
        await game.VerificationSaveToSlot("arrival");
        var path = Path.Combine(root, "arrival" + SaveSystem.Extension);
        var bytes = File.ReadAllBytes(path);
        var archive = game.VerificationOpenArchive();
        await Wait(.3);
        Check(game.VerificationArchiveReady && game.VerificationAllowsSuspend && archive.IsVisibleInTree(),
            "established paused campaign can save before opening another slot");

        T Part<T>(string name) where T : Control => game.FindChild(name, true, false) as T;
        bool OnScreen(Control item) => item?.IsVisibleInTree() == true &&
            GetViewport().GetVisibleRect().Encloses(item.GetGlobalRect());
        async Task Until(Func<bool> done, string reason, ulong limit = 60000)
        {
            var end = Time.GetTicksMsec() + limit;
            while (Time.GetTicksMsec() < end && !done()) await Wait(.08);
            if (!done()) throw new InvalidOperationException("Loading recovery timed out waiting for " + reason);
            await Wait(.2);
        }

        // Exercise the console entry too. The file can disappear between listing it and opening it.
        await game.VerificationReadMissingSlot();
        await Until(() => Part<Button>("LoadingDismiss") is { Visible: true }, "the rejection");
        var dismiss = ArchiveAction(game, "LoadingDismiss");
        Check(dismiss.Text == Loc.Get("loading.return_archive") && OnScreen(dismiss) &&
              Part<Label>("LoadingStage")?.Text == Loc.Get("save.load.empty_slot") &&
              Part<ProgressBar>("StageProgress") is { Visible: false } && game.VerificationAllowsSuspend,
            "a rejected archive gives the actual reason and keeps the working campaign available");
        await Capture("loading-rejected");
        PressArchive(game, "LoadingDismiss");
        await Until(() => !game.VerificationLoading, "the previous archive");
        Check(archive.IsVisibleInTree() && ReferenceEquals(game.VerificationWorld, original) &&
              game.VerificationLoadingInputFree, "a rejected slot returns to the same usable archive");

        const string missing = "missing-world.json";
        await game.VerificationReadMissingScenario(Path.Combine(root, missing));
        await Until(() => Part<Button>("LoadingDismiss") is { Visible: true }, "the missing scenario");
        Check(Part<Label>("LoadingStage")?.Text == Loc.Format("loading.file_missing", missing) &&
              OnScreen(ArchiveAction(game, "LoadingDismiss")) && ReferenceEquals(game.VerificationWorld, original),
            "a stale scenario card identifies the missing file without exposing the profile path");
        await Capture("loading-missing-scenario");
        PressArchive(game, "LoadingDismiss");
        await Until(() => !game.VerificationLoading, "the previous campaign after a missing scenario");

        // Hold the pending write instead of racing a small save against the frame clock.
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            game.VerificationHoldPreviousWrite(hold.Task);
            PressArchive(archive, "LoadArchiveVersion");
            await Until(() => game.VerificationWaitingForWrite, "the previous write");
            var cancel = ArchiveAction(game, "LoadingCancel");
            Check(OnScreen(cancel) && cancel.Text == Loc.Get("loading.cancel") &&
                  Part<Label>("LoadingStage")?.Text == Loc.Get("loading.wait_write") &&
                  Part<ProgressBar>("StageProgress") is { Indeterminate: true, ShowPercentage: false } &&
                  !game.VerificationLoadingInputFree, "the actual pending write is named with no invented completion value");
            await Capture("loading-wait");
            PressArchive(game, "LoadingCancel");
            await Until(() => !game.VerificationLoading, "cancellation", 10000);
            Check(!hold.Task.IsCompleted && game.VerificationLoadingInputFree && archive.IsVisibleInTree() &&
                  ReferenceEquals(original, game.VerificationWorld) && game.VerificationAllowsSuspend,
                "the old archive is usable again while its previous write is still running");
            await Capture("loading-cancelled");
        }
        finally { hold.TrySetResult(true); }

        PressArchive(archive, "LoadArchiveVersion");
        await Until(() => !game.VerificationLoading || Part<Button>("LoadingDismiss") is { Visible: true },
            "retry of the selected slot", 180000);
        Check(game.VerificationArchiveReady && !archive.Visible && !ReferenceEquals(original, game.VerificationWorld) &&
              game.VerificationLoadingInputFree && game.VerificationAllowsSuspend &&
              original.Player?.Tag == game.VerificationWorld.Player?.Tag, "retry presents the saved campaign and releases saves");
        if (!game.VerificationArchiveReady) return;
        var active = game.VerificationWorld;
        await game.VerificationFailAfterAttach("arrival");
        await Until(() => Part<Button>("LoadingDismiss") is { Visible: true }, "late failure");
        var exit = ArchiveAction(game, "LoadingDismiss");
        Check(!ReferenceEquals(active, game.VerificationWorld) && !game.VerificationAllowsSuspend &&
              !game.VerificationLoadingInputFree && !game.VerificationArchiveReady && OnScreen(exit) &&
              exit.Text == Loc.Get("Return to main menu") &&
              Part<Label>("LoadingStage")?.Text == Loc.Get("save.load.map_changed") &&
              Part<Button>("LoadingCancel") is { Visible: false },
            "an unpresented replacement cannot be saved or resumed and offers a working exit");
        await Capture("loading-install-failed");
        PressArchive(game, "LoadingDismiss");
        await Until(() => GetTree().CurrentScene is MainMenuScene, "the independent main menu", 30000);
        Check(MainMenuScene.Wanted == MenuIntent.None && MainMenuScene.WantedSlot == "" &&
              ArchiveAction(GetTree().CurrentScene, "CampaignArchive").IsVisibleInTree() &&
              Directory.EnumerateFiles(root, "*" + SaveSystem.Extension).Count() == 1 &&
              !File.Exists(path + ".bak") && File.ReadAllBytes(path).SequenceEqual(bytes),
            "menu can reopen the archive, no suspend, implicit retry or overwritten files");
        await Capture("loading-recovered");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationStartLoadingFixture(string root)
    {
        _saveRoot = root;
        VerificationLatePlayer();
        _campaignInProgress = true;
        BeginSession();
    }

    internal bool VerificationAllowsSuspend => CampaignLoadGate.CanWrite(_campaign, _campaign, _loadingGate);
    internal bool VerificationWaitingForWrite =>
        _isLoading && _loadingStage == "loading.wait_write" && !_pendingSave.IsCompleted;
    internal bool VerificationLoadingInputFree => !_globe.LoadingInputBlocked;
    internal Task VerificationReadMissingSlot() => RestoreCampaignFromSlot("absent");
    internal Task VerificationReadMissingScenario(string file) =>
        RebuildAuthoredScenarioWithLoading(new ScenarioEntry("loading_fixture", "Opening", "", file));

    internal void VerificationHoldPreviousWrite(Task hold)
    {
        if (!_pendingSave.IsCompleted) throw new InvalidOperationException("The private save is still running.");
        _pendingSave = hold;
    }

    internal Task VerificationFailAfterAttach(string slot) =>
        RunLoadingOperation("Restoring a campaign", async () =>
        {
            await RestoreArchiveVersion(slot, previous: false);
            if (!_campaignInProgress || _campaign.ProvinceMap is null)
                throw new InvalidOperationException("The private save did not reach map attachment.");
            var prior = _pendingSave;
            SaveToSlot(SaveSystem.SuspendSlot, autosave: true);
            if (!ReferenceEquals(prior, _pendingSave))
                throw new InvalidOperationException("An unfinished world wrote a suspend file.");
            throw new InvalidOperationException(Loc.Get("save.load.map_changed"));
        }, canReturn: true);
}
