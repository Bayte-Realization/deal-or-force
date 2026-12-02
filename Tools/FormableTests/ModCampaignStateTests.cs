using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// What a code mod keeps in the world: saved with it, back with a loaded save, part of the fingerprint only
/// when there is something in it. Before 2 December a compiled mod had nowhere to keep a counter past a save.
/// </summary>
static class ModCampaignStateTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL mod campaign state: " + label);
        Console.WriteLine("PASS mod campaign state: " + label);
    }

    static void Refused(Action action, string label)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, label); return; }
        Check(false, label);
    }

    [TestSuite("--mod-campaign-state-only", IncludeInDefaultRun = true,
        Description = "A code mod's own values in the campaign: kept per mod, limited, saved, loaded and fingerprinted only when present.")]
    public static void Run()
    {
        var state = new ModCampaignState();
        Check(state.IsEmpty && state.Get("a", "k") is null && state.GetNumber("a", "n", 7) == 7, "an empty store answers nothing, and numbers fall back");
        state.Set("rhine", "leader", "Adenauer");
        state.SetNumber("rhine", "months", 12.5);
        state.Set("other", "leader", "Someone else");
        Check(state.Get("rhine", "leader") == "Adenauer" && state.GetNumber("rhine", "months") == 12.5 && state.Get("other", "leader") == "Someone else",
            "each mod keeps its own values, text and numbers");
        Check(state.Keys("rhine").SequenceEqual(new[] { "leader", "months" }), "keys come back in order");
        state.Set("other", "leader", null);
        Check(state.Get("other", "leader") is null && !state.Tables.Any(t => t.Key == "other"), "null removes a key, and an empty table goes with it");
        Refused(() => state.Set("rhine", "", "x"), "an empty key is refused");
        Refused(() => state.Set("rhine", new string('k', ModCampaignState.MaxKeyLength + 1), "x"), "a key past the limit is refused");
        Refused(() => state.Set("rhine", "big", new string('v', ModCampaignState.MaxValueLength + 1)), "a value past the limit is refused");
        Refused(() => state.SetNumber("rhine", "nan", double.NaN), "NaN is refused");

        var world = ExclaveSupplyTests.Rack(); // a world with a province map: a save needs one
        var clean = CampaignFingerprint.Of(world);
        world.ModState.Set("rhine", "leader", "Adenauer");
        var marked = CampaignFingerprint.Of(world);
        Check(marked != clean, "a value in the store is part of the world's fingerprint");
        world.ModState.Set("rhine", "leader", null);
        Check(CampaignFingerprint.Of(world) == clean, "and an empty store leaves the fingerprint as it was without one");

        var folder = Path.Combine(Path.GetTempPath(), "dof-modstate-" + Guid.NewGuid().ToString("N"));
        try
        {
            SaveSystem.Save(folder, "plain", world, "");
            world.ModState.SetNumber("rhine", "months", 3);
            world.ModState.Set("rhine", "note", "line one\nline two «кириллица»");
            SaveSystem.Save(folder, "modded", world, "");
            var loaded = SaveSystem.Load(folder, "modded", "");
            Check(loaded.Success, "the save with mod state loads: " + loaded.Warning);
            Check(loaded.Campaign.ModState.GetNumber("rhine", "months") == 3 && loaded.Campaign.ModState.Get("rhine", "note") == "line one\nline two «кириллица»",
                "the values come back with a loaded save, text as it was");
            var plain = SaveSystem.Load(folder, "plain", "");
            Check(plain.Success && plain.Campaign.ModState.IsEmpty, "a save made without mod state loads with an empty store");
            // The two loaded worlds differ by the store alone: with it, the fingerprints differ; emptied, they match.
            Check(CampaignFingerprint.Of(loaded.Campaign) != CampaignFingerprint.Of(plain.Campaign), "the loaded store counts in the loaded world's fingerprint");
            foreach (var key in loaded.Campaign.ModState.Keys("rhine").ToArray()) loaded.Campaign.ModState.Set("rhine", key, null);
            Check(CampaignFingerprint.Of(loaded.Campaign) == CampaignFingerprint.Of(plain.Campaign), "and nothing else in the save changed with it");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

        var imported = new ModCampaignState();
        imported.Import(new() { ["rhine"] = new() { ["ok"] = "1", [""] = "empty key", ["big"] = new string('v', ModCampaignState.MaxValueLength + 1) }, [""] = new() { ["x"] = "y" } });
        Check(imported.Get("rhine", "ok") == "1" && imported.Keys("rhine").Count == 1 && imported.Tables.Count() == 1,
            "a save's rows past the limits are dropped, not loaded: a save is not trusted input");
    }
}
