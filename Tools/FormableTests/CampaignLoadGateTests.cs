// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;

internal static class CampaignLoadGateTests
{
    [TestSuite("--campaign-loading-only", IncludeInDefaultRun = false,
        Description = "Archive rejection, cancelled scenario catalogues, suspend safety and repeated entry.")]
    public static void Run()
    {
        using var sandbox = new SaveFixtureDirectory("campaign-loading");
        using var restore = new ScenarioCatalogScope();
        var root = sandbox.Folder;
        var current = ExclaveSupplyTests.Rack();
        SaveSystem.Save(root, "arrival", current, "original-mod");
        var path = Path.Combine(root, "arrival" + SaveSystem.Extension);
        var original = File.ReadAllBytes(path);
        Check(CampaignLoadGate.CanWrite(current, current, null) && !CampaignLoadGate.CanWrite(null, null, null),
            "an established world can save and an empty boot cannot");
        Check(CampaignLoadGate.MapStalled(180_001, 60_000, 0) &&
              !CampaignLoadGate.MapStalled(600_001, 60_000, 600_000) &&
              !CampaignLoadGate.MapStalled(720_001, 700_000, 600_000) &&
              CampaignLoadGate.MapStalled(720_001, 60_000, 600_000),
            "background time cannot cause an immediate map timeout and a real stall still expires");

        var rejected = new CampaignLoadGate();
        var missing = SaveSystem.Load(root, "absent", "original-mod");
        Check(!missing.Success && missing.Warning == Loc.Get("save.load.empty_slot") && !rejected.Installing &&
              CampaignLoadGate.CanWrite(current, current, rejected), "rejection leaves the old world writable");

        var waiting = new CampaignLoadGate();
        var writer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = waiting.WaitForWriter(writer.Task);
        Check(!wait.IsCompleted && waiting.Cancel() && wait.Wait(TimeSpan.FromSeconds(3)) && !writer.Task.IsCompleted &&
              Throws<OperationCanceledException>(waiting.Checkpoint), "cancelling the wait leaves the write running");
        var retry = new CampaignLoadGate();
        var nextWait = retry.WaitForWriter(writer.Task);
        writer.SetResult(true);
        Check(nextWait.Wait(TimeSpan.FromSeconds(3)) && !retry.CancelRequested,
            "a new read still waits for the outstanding write");

        CheckScenarioCancellation(root, current);
        var repeat = new CampaignLoadGate();
        var loaded = SaveSystem.Load(root, "arrival", "original-mod");
        Check(loaded.Success && string.IsNullOrEmpty(loaded.Warning), "the same slot opens on retry");
        var next = loaded.Campaign;
        using (var catalogs = new ScenarioCatalogScope()) repeat.BeginInstall(next, catalogs);
        Check(CampaignLoadGate.CanWrite(current, current, repeat) && !repeat.Cancel(),
            "until replacement only the still-active old world can suspend");
        Check(!CampaignLoadGate.CanWrite(next, next, repeat) && !CampaignLoadGate.CanWrite(current, next, repeat),
            "neither a suspend nor an older queued save can write the attached world");
        Check(Throws<InvalidOperationException>(() => repeat.Presented(current)) &&
              !CampaignLoadGate.CanWrite(next, next, repeat), "an unrelated frame cannot release the pending world");
        next.AttachProvinceTopology(current.ProvinceMap);
        repeat.Presented(next);
        Check(!repeat.Installing && !repeat.Cancel() && CampaignLoadGate.CanWrite(next, next, repeat) &&
              !CampaignLoadGate.CanWrite(current, next, null), "the presented world accepts a new suspend only for itself");
        SaveSystem.Save(root, SaveSystem.SuspendSlot, next, "original-mod");
        Check(SaveSystem.Load(root, SaveSystem.SuspendSlot, "original-mod").Success &&
              original.SequenceEqual(File.ReadAllBytes(path)), "a fresh suspend opens and the selected file is byte-identical");
        sandbox.Passed();
    }

    private static void CheckScenarioCancellation(string root, Campaign current)
    {
        var cancelled = new CampaignLoadGate();
        var oldFolders = ScenarioContent.Folders.ToArray();
        var oldLayer = ModOverlayPolicy.ScenarioLayer;
        var folder = Directory.CreateDirectory(Path.Combine(root, "mod", "scenarios", "opening")).FullName;
        var snapshot = Path.Combine(folder, "world.json");
        var manifestFile = Path.Combine(folder, "scenario.json");
        File.WriteAllText(manifestFile, """
            {"id":"loading_fixture","name":"Opening","world":"world.json","replace_paths":["events"]}
            """);
        Check(ScenarioManifestLoader.TryParseFile(manifestFile, out var manifest, out _),
            "the private scenario declares its own event files");
        var entry = new ScenarioEntry("loading_fixture", "Opening", "", snapshot, manifestFile, Manifest: manifest);
        int count = current.ProvinceMap.ProvinceCount;
        Check(Throws<FileNotFoundException>(() => ScenarioLibrary.Create(entry, 41, count)) &&
              ReferenceEquals(oldLayer, ModOverlayPolicy.ScenarioLayer), "a missing mod file leaves no scenario exclusions");
        File.WriteAllText(snapshot, SaveSystem.ExportScenarioJson(current, entry.Id));
        using (var catalogs = new ScenarioCatalogScope())
        {
            var candidate = SaveSystem.Load(root, "arrival", "different-mod");
            Check(candidate.Success && candidate.Warning == Loc.Get("save.load.different_mods"),
                "the archive still reports a changed mod set");
            var scenario = ScenarioLibrary.Create(entry, 42, count);
            Check(ModOverlayPolicy.IsBasePathReplaced("events"), "the repaired mod opens with its own event layer");
            ScenarioContent.Use([folder]);
            Check(cancelled.Cancel() && !cancelled.Cancel() && cancelled.CancelRequested,
                "a stop request during a read is idempotent");
            Check(Throws<OperationCanceledException>(() => cancelled.BeginInstall(scenario, catalogs)) &&
                  !cancelled.Installing && CampaignLoadGate.CanWrite(current, current, cancelled),
                "a completed read cannot publish after cancellation");
        }
        Check(ScenarioContent.Folders.SequenceEqual(oldFolders) && ReferenceEquals(oldLayer, ModOverlayPolicy.ScenarioLayer),
            "the previous scenario content and exclusions are active again");
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("FAIL loading " + detail);
        Console.WriteLine("PASS loading " + detail);
    }
}
