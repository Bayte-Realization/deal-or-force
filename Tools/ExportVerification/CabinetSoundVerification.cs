using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyMenuMusic(MainMenuScene menu)
    {
        await ConfigureVerificationWindow();
        var viewport = menu.GetViewport();
        var player = MusicDirector.Ensure(menu);
        var opening = SettingsCatalog.Chosen("menu_music_opening");
        var volume = SettingsCatalog.Number("volume_music");
        var fade = MusicCatalog.Director.FadeSeconds;
        var row = menu.FindChild("MenuMusicStrip", true, false) as Control;
        var pause = row?.FindChild("MenuMusicPause", true, false) as Button;
        var next = row?.FindChild("MenuMusicNext", true, false) as Button;
        var title = row?.FindChild("MenuTrack", true, false) as Label;
        var stamp = menu.FindChild("GameVersion", true, false) as Label;
        Check(row is not null && pause is not null && next is not null && title is not null && stamp is not null,
            "menu player is part of the title screen");
        if (row is null || pause is null || next is null || title is null || stamp is null) return;
        void Tap(Button button)
        {
            var point = button.GetGlobalTransformWithCanvas() * (button.Size * .5f);
            using var move = new InputEventMouseMotion { Position = point, GlobalPosition = point };
            using var down = new InputEventMouseButton { Position = point, GlobalPosition = point, ButtonIndex = MouseButton.Left,
                Pressed = true, ButtonMask = MouseButtonMask.Left };
            using var up = new InputEventMouseButton { Position = point, GlobalPosition = point, ButtonIndex = MouseButton.Left };
            viewport.PushInput(move, true);
            viewport.PushInput(down, true);
            viewport.PushInput(up, true);
        }
        try
        {
            MusicCatalog.Director.FadeSeconds = .25f;
            SettingsCatalog.Store("menu_music_opening", "before_the_vote");
            player.FollowScene(menu, () => MusicCatalog.Moment.Menu);
            await Wait(.95);
            Check(row.IsVisibleInTree() && !row.GetGlobalRect().Intersects(stamp.GetGlobalRect()) &&
                menu.GetGlobalRect().Encloses(row.GetGlobalRect()), "music controls clear the build stamp and fit on screen");
            Check(!pause.GetGlobalRect().Intersects(next.GetGlobalRect()) && pause.Size.X >= 46 && next.Size.X >= 46 &&
                pause.AccessibilityName == Loc.Get("Pause soundtrack") && next.AccessibilityName == Loc.Get("Next track"),
                "playback controls have distinct hit targets and localized accessible names");
            Check(player.CurrentTrackId == "before_the_vote" && title.Text == player.CurrentTrack && title.Visible,
                "opening title is taken from the playing deck");
            await Capture("menu-music");
            Tap(pause);
            await Wait(.2);
            Check(player.Paused && pause.AccessibilityName == Loc.Get("Resume soundtrack"),
                "pause acts on the shared deck and flips to resume");
            Tap(next);
            await Wait(.95);
            Check(!player.Manual && !player.Paused && player.CurrentTrackId is not ("before_the_vote" or "") &&
                title.Text == player.CurrentTrack, "next resumes in the menu pool and stays automatic");
            menu.Call("ShowSettings");
            await Wait(.15);
            Check(!row.IsVisibleInTree(), "player never covers settings");
            menu.Call("HideSettings");
            await Wait(.15);
            Check(row.IsVisibleInTree(), "player returns with the menu");
            SettingsCatalog.Store("volume_music", 0f);
            await Wait(.65);
            Check(!row.IsVisibleInTree(), "zero music volume leaves no phantom controls");
            SettingsCatalog.Store("volume_music", volume);
            player.FollowScene(menu, () => MusicCatalog.Moment.Campaign,
                () => new MusicReadout(MusicMood.War, "test"));
            await Wait(.95);
            Check(!player.Manual && player.CurrentTrackId is not ("before_the_vote" or "ferry_at_seven" or "") &&
                player.GetChildren().OfType<AudioStreamPlayer>().Count(p => p.Stream is not null) == 1,
                "automatic campaign music uses one deck after leaving the menu");
        }
        finally
        {
            MusicCatalog.Director.FadeSeconds = fade;
            SettingsCatalog.Store("menu_music_opening", opening);
            SettingsCatalog.Store("volume_music", volume);
        }
    }

    private async Task VerifyCabinetSound(DealOrForceGame game)
    {
        game.VerificationPause();
        var world = game.VerificationWorld;
        var originalState = CampaignFingerprint.Of(world);
        var rng = world.Random.State;
        var master = SettingsCatalog.Number("volume_master");
        var effects = SettingsCatalog.Number("volume_effects");
        var originalMix = SettingsCatalog.Flag("cabinet_effects");
        var opening = SettingsCatalog.Chosen("menu_music_opening");
        var director = MusicDirector.Ensure(game);
        var fade = MusicCatalog.Director.FadeSeconds;
        try
        {
            Check(game.VerificationRecordings < SoundCatalog.Count, "unused campaign cues stay on disk");
            GD.Print($"AUDIO_RESIDENT startup={game.VerificationRecordings} declared={SoundCatalog.Count}");
            SettingsCatalog.Store("volume_master", .8f);
            SettingsCatalog.Store("volume_effects", .75f);
            game.VerificationMasterVolume();
            foreach (var alt in new[] { false, true })
            {
                game.VerificationMix(alt);
                foreach (var cue in SoundCatalog.All)
                {
                    if (cue.Recording(true) == cue.File && cue.Name is not ("army_move" or "ui_error")) continue;
                    Check(AudioAssets.Exists(cue.Recording(alt)) && game.VerificationCueDuration(cue) > .01,
                        "decode " + cue.Name + " alternate=" + alt);
                }
                foreach (var bed in new[] { "land_calm", "mountain_snow", "sea_coast" })
                {
                    var file = SoundCatalog.AmbienceRecording(bed, alt);
                    var preview = AudioAssets.Load(file);
                    var loop = AudioAssets.Recording(file, file, loop: true);
                    Check(loop is AudioStreamOggVorbis { Loop: true } && loop.GetLength() >= 2 &&
                        preview is AudioStreamOggVorbis { Loop: false } && loop != preview,
                        "ambient loop is separate from preview " + bed + " alternate=" + alt);
                }
            }
            Check(game.VerificationMutedQueue(), "mute drops stale alerts and releases ducking immediately");
            SettingsCatalog.Store("volume_effects", .75f);
            game.VerificationMasterVolume();

            var readyBy = Time.GetTicksMsec() + (ulong)((fade + 3) * 1000);
            while (director.VerificationChanging && Time.GetTicksMsec() < readyBy) await Wait(.1);
            Check(!director.VerificationChanging, "arrival crossfade has completed");
            // Exercise the same decks and gain curves at short intervals. The
            // normal soundtrack-player test covers the full production timing.
            MusicCatalog.Director.FadeSeconds = .25f;
            SettingsCatalog.Store("menu_music_opening", "before_the_vote");
            director.FollowScene(game, () => MusicCatalog.Moment.Menu);
            await Wait(.7);
            Check(director.CurrentTrackId == "before_the_vote" && director.PlaybackLength > 120,
                "configured opening is actually playing");
            Check(director.PlayTrack("ferry_at_seven"), "manual peace recording can be selected");
            await Wait(.7);
            director.FollowScene(game, () => MusicCatalog.Moment.Campaign,
                () => new MusicReadout(MusicMood.War, "test"));
            await Wait(.5);
            Check(director.Manual && director.CurrentTrackId == "ferry_at_seven" && director.PlaybackLength > 140,
                "manual playback survives a change of scene and mood");
            director.ResumeAutomatic();
            await Wait(1);
            Check(!director.Manual && director.CurrentTrackId is not ("ferry_at_seven" or "before_the_vote" or ""),
                "automatic wartime playback leaves both quiet recordings");
            Check(director.GetChildren().OfType<AudioStreamPlayer>().Count(p => p.Stream is not null) == 1,
                "completed crossfade releases the outgoing recording");
            Check(CampaignFingerprint.Of(world) == originalState && world.Random.State == rng,
                "changing music and effects leaves simulation and random state untouched");
        }
        finally
        {
            MusicCatalog.Director.FadeSeconds = fade;
            SettingsCatalog.Store("volume_master", master);
            SettingsCatalog.Store("volume_effects", effects);
            SettingsCatalog.Store("menu_music_opening", opening);
            game.VerificationMix(originalMix);
            game.VerificationMasterVolume();
        }
    }
}

public partial class MusicDirector
{
    internal bool VerificationChanging => _transition.IsChanging;
}

public partial class DealOrForceGame
{
    internal int VerificationRecordings => _strategicCues.Count;
    internal void VerificationMix(bool other)
    {
        SettingsCatalog.Store("cabinet_effects", other);
        ApplySetting("cabinet_effects");
    }
    internal void VerificationMasterVolume() => ApplyVolumes();
    internal double VerificationCueDuration(SoundCatalog.Cue cue) =>
        TryRecording(cue, out var stream) ? stream.GetLength() : 0;
    internal bool VerificationMutedQueue()
    {
        foreach (var player in _audioChannels.Values) player.Stop();
        _lastCueAt.Clear();
        _strategicAudioQueue.Clear();
        PlayStrategicCue("war_declared");
        PlayStrategicCue("peace_signed");
        var queued = _strategicAudioQueue.Count == 1;
        SettingsCatalog.Store("volume_effects", 0f);
        ApplyVolumes();
        var result = queued && _strategicAudioQueue.Count == 0 && !_audioChannels.Values.Any(p => p.Playing) &&
            MusicDirector.Ensure(this).CueFocusGain == 1 && _mapAmbience.CueFocusGain == 1;
        PlayStrategicCue("news_nuclear_detonation");
        return result && _strategicAudioQueue.Count == 0 && !_audioChannels.Values.Any(p => p.Playing);
    }
}
