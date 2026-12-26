using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class CabinetSoundTests
{
    [TestSuite("--cabinet-sound-only", IncludeInDefaultRun = true,
        Description = "Score, ordering, layer replacement and optional foley in both mixes.")]
    public static void Run()
    {
        SoundCatalog.Load(force: true, notify: false);
        MusicCatalog.Load(force: true, notify: false);
        try
        {
            CheckScore();
            CheckRecordings();
            CheckOverrides();
        }
        finally
        {
            SoundCatalog.Load(force: true, notify: false);
        }
    }

    private static void CheckScore()
    {
        const string vote = "before_the_vote", ferry = "ferry_at_seven";
        var menu = MusicTransport.AutomaticPool(MusicCatalog.Moment.Menu, true, MusicMood.Calm);
        Check(menu.Count(t => t.Name == vote) == 1 && menu.All(t => t.Name != ferry),
            "opening theme on the menu, ferry only in the campaign");
        foreach (var mood in Enum.GetValues<MusicMood>())
        {
            var campaign = MusicTransport.AutomaticPool(MusicCatalog.Moment.Campaign, true, mood);
            Check(campaign.All(t => t.Name != vote) &&
                campaign.Any(t => t.Name == ferry) == (mood is MusicMood.Calm or MusicMood.Recovery),
                "adaptive playlist for " + mood);
        }
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in new[] { vote, "menu_theme_atlas" })
        {
            var first = MusicTransport.Rotation(menu, missing, "", new Random(11), track).ToArray();
            Check(first.First().Name == track && first.Select(t => t.Name).Distinct().Count() == menu.Count,
                "selected opening plays once and no candidate is lost");
            Check(MusicTransport.Rotation(menu, missing, track, new Random(11)).First().Name != track,
                "the next automatic choice avoids an immediate repeat");
            missing.Add(track);
            var pool = MusicTransport.Rotation(menu, missing, "", new Random(11), track).ToArray();
            Check(pool.Length == menu.Count - 1 && pool.All(t => t.Name != track), "missing opening falls back");
            missing.Clear();
        }
    }

    private static void CheckRecordings()
    {
        var pairs = SoundCatalog.All.Where(t => t.Recording(true) != t.Recording(false)).ToArray();
        Check(pairs.Length == 32, "32 alternate recordings preserve the classic sounds");
        foreach (var cue in pairs)
            Check(cue.Recording(true).Contains("/audio/cabinet/") && !string.IsNullOrEmpty(cue.Recording(false)),
                "paired cue " + cue.Name);
        foreach (var id in new[] { "ui_error", "army_move" })
            Check(SoundCatalog.Has(id) && SoundCatalog.GetChannel(SoundCatalog.Get(id).Channel).Independent,
                "dedicated order feedback on the interface channel " + id);
        var emergency = SoundCatalog.Get("news_nuclear_detonation");
        Check(!emergency.Yielding && SoundCatalog.GetChannel(emergency.Channel).Priority >
            SoundCatalog.GetChannel(SoundCatalog.Get("war_declared").Channel).Priority, "emergency priority");
        Check(SoundCatalog.AmbienceBeds.Keys.Count(b => SoundCatalog.AmbienceRecording(b, true) !=
            SoundCatalog.AmbienceRecording(b, false)) == 3, "three interchangeable landscapes");
    }

    private static void CheckOverrides()
    {
        var errors = new List<string>();
        var stock = SoundCatalog.Get("map_select");
        const string root = "res://custom/sound";
        void Merge(string json) => SoundCatalog.Merge(json, root, "cabinet test", errors);
        Merge("""{"cues":{"map_select":{"cooldown_ms":371}}}""");
        var tuned = SoundCatalog.Get("map_select");
        Check(tuned.Recording(true) == stock.Recording(true) && tuned.CooldownMs == 371, "metadata keeps both takes");
        Merge("""{"cues":{"map_select":{"file":"tap.wav"},"game_pause":"hold.wav"},"map_ambience":{"beds":{"land_calm":"plain.ogg"}}}""");
        foreach (var mode in new[] { false, true })
        {
            Check(SoundCatalog.Get("map_select").Recording(mode) == root + "/tap.wav" &&
                SoundCatalog.Get("game_pause").Recording(mode) == root + "/hold.wav",
                "custom cue wins in both mixes, alternate=" + mode);
            Check(SoundCatalog.AmbienceRecording("land_calm", mode) == root + "/plain.ogg",
                "custom landscape wins in both mixes, alternate=" + mode);
        }
        Merge("""{"cues":{"map_select":{"alternate_file":"soft.wav"}},"map_ambience":{"alternate_beds":{"land_calm":"rain.ogg"}}}""");
        Check(errors.Count == 0 && SoundCatalog.Get("map_select").Recording(true) == root + "/soft.wav" &&
            SoundCatalog.AmbienceRecording("land_calm", true) == root + "/rain.ogg", "mods may provide paired sounds");
        Merge("""{"cues":{"map_select":{"alternate_file":42}},"map_ambience":{"alternate_beds":{"unknown":"wrong.ogg"}}}""");
        Check(errors.Count == 2 && SoundCatalog.Get("map_select").Recording(true) == root + "/soft.wav",
            "invalid declarations are reported without losing the previous take");
        Merge("""{"cues":{"map_select":{"alternate_file":null}},"map_ambience":{"beds":{"land_calm":null}}}""");
        Check(SoundCatalog.Get("map_select").Recording(true) == root + "/tap.wav" &&
            SoundCatalog.AmbienceRecording("land_calm", true) == "", "explicit removal clears alternate references");
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Cabinet sound: " + description);
        Console.WriteLine("PASS Cabinet sound " + description);
    }
}
