using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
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
