using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using DealOrForce.Simulation;

static class MusicTransportTests
{
    static void Check(bool ok, string message)
    { if (!ok) throw new Exception("music transport: " + message); Console.WriteLine("PASS music transport: " + message); }

    public static void Run()
    {
        var c = new Campaign(91831); var fingerprint = CampaignFingerprint.Of(c); var rng = c.Random.State;
        var p = new MusicTransport(); var tracks = new[] { "first", "middle", "last" };
        Check(!p.Manual && !p.Paused && !p.TakeSelection(out _), "starts with ordinary adaptive playback");
        Check(!p.Select("missing", tracks) && !p.Manual, "unknown ID cannot seize the transport");
        Check(!p.Select(null, tracks) && !p.Select("", tracks) && !p.Select("first", null), "invalid selection is a no-op");
        Check(p.Select("FIRST", tracks) && p.Selection == "first" && p.Manual, "selection keeps canonical identity, not translated title");
        Check(p.TakeSelection(out var selected) && selected == "first", "audio deck takes a pending request once");
        Check(!p.TakeSelection(out _), "reading a request does not restart the recording every frame");
        p.Select("middle", tracks); p.Select("last", tracks);
        Check(p.TakeSelection(out selected) && selected == "last", "latest rapid choice wins, not a stale crossfade callback");
        p.Select("middle", tracks); p.SetPaused(true);
        Check(!p.TakeSelection(out _) && p.Paused && p.Manual, "pause retains a pending choice without consuming it");
        p.SetPaused(false);
        Check(p.TakeSelection(out selected) && selected == "middle", "resume retains selection");
        Check(MusicTransport.Neighbour(tracks, "last", 1) == "first", "next wraps in ordered playlist");
        Check(MusicTransport.Neighbour(tracks, "first", -1) == "last", "previous wraps in ordered playlist");
        Check(MusicTransport.Neighbour(tracks, "MIDDLE", -1) == "first", "neighbour identity is case insensitive");
        Check(MusicTransport.Neighbour(tracks, "removed", 1) == "first" && MusicTransport.Neighbour(tracks, "removed", -1) == "last",
            "changed catalogue has a defined browsing fallback");
        Check(MusicTransport.Neighbour(Array.Empty<string>(), "first", 1) == "" && MusicTransport.Neighbour(null, "first", 1) == "",
            "empty catalogue cannot divide by zero");
        Check(MusicTransport.Neighbour(tracks, "first", 0) == "", "zero direction does not secretly skip a track");
        Check(MusicTransport.Neighbour(new[] { "only" }, "only", -1) == "only", "single recording can replay");
        Check(MusicTransport.StepOrder(tracks, "FIRST", 1).First(id => id != "middle") == "last" &&
            MusicTransport.StepOrder(tracks, "last", -1).First(id => id != "middle") == "first",
            "a failed middle track keeps the cursor moving in the requested direction");
        Check(MusicTransport.StepOrder(tracks, "middle", -1).SequenceEqual(new[] { "first", "last", "middle" }),
            "even an entirely broken playlist is tried at most once per entry");
        var pool = tracks.Select(id => new MusicCatalog.Track(id, id, MusicCatalog.Moment.Campaign, 1)).ToArray();
        var unavailable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rotation = MusicTransport.Rotation(pool, unavailable, "FIRST", new Random(12)).Select(t => t.Name).ToArray();
        Check(rotation.Length == 3 && rotation.Distinct().Count() == 3 && rotation[^1] == "first",
            "a compatible current track is retried only after every new candidate fails");
        unavailable.Add("middle"); unavailable.Add("last");
        Check(MusicTransport.Rotation(pool, unavailable, "first", new Random(12)).Single().Name == "first" &&
            !MusicTransport.Rotation(pool[1..], unavailable, "first", new Random(12)).Any(),
            "only a recording in the active pool can be the fallback");
        unavailable.Add("first");
        Check(!MusicTransport.Rotation(pool, unavailable, "first", new Random(12)).Any(),
            "no fallback resurrects a known missing recording");
        p.SetPaused(true); p.Select("first", tracks);
        Check(!p.Paused, "explicit play resumes music, not campaign time");
        p.SetPaused(true); p.Automatic();
        Check(!p.Manual && !p.Paused && p.Selection == "" && !p.TakeSelection(out _), "returning to automatic discards pending manual intent");
        Check(MusicTransport.Presence(false, false) == "Automatic soundtrack follows the campaign.", "the rail says the director is choosing");
        Check(MusicTransport.Presence(true, false) == "Manual playlist. Keeps playing when this window closes.", "a chosen track is still the line after the gallery shuts");
        Check(MusicTransport.Presence(false, true) == "Soundtrack paused. The campaign clock is unchanged."
            && MusicTransport.Presence(true, true) == "Soundtrack paused. The campaign clock is unchanged.", "pause does not move the campaign clock");
        Check(CampaignFingerprint.Of(c) == fingerprint && c.Random.State == rng && c.IsPaused,
            "all transport operations are independent of campaign state and random sequence");
        MusicCatalog.Load();
        var count = MusicCatalog.Count;
        var root = Path.Combine(Directory.GetParent(GameDataLoader.DataFolder("music")).Parent.FullName,
            "mods", "_templates", "soundtrack-data");
        var errors = new List<string>();
        try
        {
            MusicCatalog.LoadTree(Path.Combine(root, "music"), "res://mods/example_soundtrack/music", errors);
            var declared = MusicCatalog.All.FirstOrDefault(t => t.Name == "example_modder_track");
            Check(errors.Count == 0 && MusicCatalog.Count == count + 1, "delivered YAML template adds a real track through the package reader");
            Check(declared.File == "res://game/music/audio/quiet_current.ogg" && declared.VolumeDb == -3 && !declared.Loop,
                "template preserves explicit base asset, gain and playback policy");
            Check(MusicCatalog.For(MusicCatalog.Moment.Campaign, MusicMood.Calm).Any(t => t.Name == declared.Name),
                "mod track can participate in automatic campaign selection too");
            MusicCatalog.Merge("""
                {"tracks":{
                    "probe_conditional":{"file":"cue.ogg","moods":["systemiccrisis"],"loop":true},
                    "probe_ordinary":{"file":"cue.ogg","moods":["war"]},
                    "probe_untagged":{"file":"cue.ogg","loop":true},
                    "probe_any":{"file":"cue.ogg","moods":["any"],"loop":true}
                }}
                """, "res://game/music", "rotation fixture", errors);
            const MusicCatalog.Moment campaign = MusicCatalog.Moment.Campaign;
            var flat = MusicTransport.AutomaticPool(campaign, false, MusicMood.SystemicCrisis).Select(t => t.Name).ToArray();
            Check(errors.Count == 0 && !flat.Contains("probe_conditional") && flat.Contains("probe_ordinary") &&
                flat.Contains("probe_untagged") && flat.Contains("probe_any"),
                "nonadaptive campaigns keep unrestricted loops and ordinary music without conditional loops");
            Check(MusicTransport.AutomaticPool(campaign, true, MusicMood.SystemicCrisis).Any(t => t.Name == "probe_conditional") &&
                !MusicTransport.AutomaticPool(campaign, true, MusicMood.Calm).Any(t => t.Name == "probe_conditional"),
                "adaptive playback still follows a special loop's mood");
            Check(MusicTransport.AutomaticPool(MusicCatalog.Moment.Menu, false, MusicMood.Any).Any(t => t.Name == "probe_conditional")
                && p.Select("probe_conditional", MusicCatalog.All.Select(t => t.Name).ToArray()),
                "menu and explicit selection retain eligible mod recordings");
        }
        finally { MusicCatalog.Load(); }
    }
}
