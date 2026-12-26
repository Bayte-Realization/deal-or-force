using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyAudioFocus(DealOrForceGame game)
    {
        var world = game.VerificationWorld;
        world.IsPaused = true;
        var args = OS.GetCmdlineUserArgs();
        var previewAt = System.Array.IndexOf(args, "--preview-media-id");
        var previewId = previewAt >= 0 && previewAt + 1 < args.Length ? args[previewAt + 1] : "quiet_current";
        var preview = MediaLibraryCatalog.Find(previewId);
        Check(preview is { Kind: LibraryMediaKind.Music }, "requested preview names a delivered music recording: " + previewId);
        var before = CampaignFingerprint.Of(world);
        var music = MusicDirector.Ensure(game);
        music.ClearCueFocus();
        var stream = music.GetChildren().OfType<AudioStreamPlayer>().FirstOrDefault(player => player.Playing);
        Check(stream?.Stream is not null, "native music deck has an imported recording");
        var recording = stream?.Stream;
        var position = stream?.GetPlaybackPosition() ?? 0;
        var audible = SettingsCatalog.Number("volume_master") * SettingsCatalog.Number("volume_effects") > .0005f;
        game.VerificationPlayAudioCue("war_declared");
        foreach (var (request, fallback) in new[] { ("ui_error", "action_denied"), ("army_move", "support_order") })
        {
            var result = game.VerificationInterfaceCue(request, fallback, audible);
            Check(result.Routing, $"{request} uses the base cue only without an explicit mod declaration");
            Check(result.Playback, $"{request} resolves to the loaded interface stream and respects mute");
            Check(result.Cooldown, $"{request} and its resolved cue share a single cooldown");
            Check(result.Warning, $"{request} leaves the active strategic warning and queue alone");
        }
        await Wait(.3);
        Check(audible ? music.CueFocusGain < .6f : music.CueFocusGain == 1,
            "only an actually started strategic cue ducks music; gain=" + music.CueFocusGain);
        Check(audible ? game.VerificationAmbienceFocus() < .4f : game.VerificationAmbienceFocus() == 1,
            "the same strategic cue gives ambience its own lower mix target");
        Check(stream is not null && stream.Stream == recording && stream.GetPlaybackPosition() >= position,
            "ducking does not reload or restart the music recording");
        var focus = music.CueFocusGain;
        game.VerificationPlayAudioCue("ui_select");
        await Wait(.15);
        Check(music.CueFocusGain <= focus + .001f,
            "a navigation click does not release or pump a stronger cue's focus");
        music.SuppressForAudition(true);
        game.VerificationSuppressAmbience(true);
        await Wait(.1);
        Check(music.GetChildren().OfType<AudioStreamPlayer>().All(player => player.VolumeDb <= -79),
            "audition suppresses both decks immediately even during cue focus");
        Check(game.VerificationAmbienceSilent(), "audition immediately silences every map layer");
        music.SuppressForAudition(false);
        game.VerificationSuppressAmbience(false);
        await Wait(5);
        Check(music.CueFocusGain > .85f && game.VerificationAmbienceFocus() > .85f,
            "music and ambience release their focus after the report");
        music.ClearCueFocus();
        Check(music.CueFocusGain == 1, "session release clears residual focus exactly");
        foreach (var language in new[] { "english", "russian" })
        foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1280, 720) })
        {
            Loc.Language = language;
            game.Call("RefreshLocalisedText");
            GetTree().Root.Size = size;
            game.VerificationShowAudioPreview(previewId);
            (game.FindChild("PlayMediaPreview", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(.2);
            Check(game.VerificationAudioPreviewPlaying(previewId), "recording imports, plays and uses its declared trim " + language + " " + size.X);
            Check((game.FindChild("MediaTitle", true, false) as Label)?.Text == Loc.Get(preview?.Name ?? ""),
                "music title is localised " + language);
            Check((game.FindChild("LoopMediaPreview", true, false) as CheckBox)?.Text == Loc.Get("Repeat recording"),
                "repeat control survives a live language switch " + language);
            var wave = game.FindChild("MediaWaveform", true, false) as MediaWaveform;
            var slider = game.FindChild("MediaSeek", true, false) as HSlider;
            var pause = game.FindChild("PauseMediaPreview", true, false) as Button;
            Check(wave != null && slider != null && pause != null && wave.Size.X > slider.Size.X * .75f,
                "waveform uses the available preview width " + language + " " + size.X);
            if (wave != null && slider != null && pause != null)
            {
                pause.EmitSignal(BaseButton.SignalName.Pressed);
                var middle = wave.Size * .5f;
                void Tap(bool down) => wave._GuiInput(new InputEventMouseButton
                    { Pressed = down, ButtonIndex = MouseButton.Left, Position = middle });
                Tap(true);
                wave._GuiInput(new InputEventMouseMotion { Position = middle + new Vector2(0, 25) });
                Tap(false);
                Check(slider.Value < slider.MaxValue * .25, "scroll gesture does not change the preview position");
                Tap(true); Tap(false);
                await Wait(.15);
                Check(game.VerificationPreviewMidpoint(true), "waveform locates the midpoint without resuming");
                game.VerificationRefreshSoundtrackForPreview();
                Check((game.FindChild("SoundtrackStatus", true, false) as Label)?.Text ==
                      Loc.Get("Campaign music is muted during preview."), "suppressed game music is labelled separately from preview");
                await Capture("audio-library-" + previewId + "-" + language + "-" + size.X);
                pause.EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(.15);
                Check(game.VerificationPreviewMidpoint(false), "player resumes from the chosen position");
                var previousStream = (game.FindChild("MediaAudition", true, false) as AudioStreamPlayer)?.Stream;
                (game.FindChild("PlayMediaPreview", true, false) as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(.1);
                Check(game.VerificationPreviewRestarted(previousStream), "restart reuses the loaded sample from the beginning");
            }
            game.VerificationCloseMusicLibrary();
            Check(game.VerificationPreviewReleased(), "closing the library releases the preview stream");
        }
        Check(CampaignFingerprint.Of(world) == before, "audio rendering and cue focus change no campaign state");
    }
}

public partial class DealOrForceGame
{
    internal (bool Routing, bool Playback, bool Cooldown, bool Warning) VerificationInterfaceCue(
        string request, string fallback, bool audible)
    {
        // Exercise both catalogue shapes without mutating the live game or mod catalogue.
        var custom = new SoundCatalog.Cue(request, "custom.wav", "custom", -3f, 42, false);
        var explicitCue = ResolveStrategicCue(request, key => key == request ? custom : SoundCatalog.Get(key));
        var inherited = ResolveStrategicCue(request, key => key == request ? default : SoundCatalog.Get(key));
        var routing = explicitCue.File == custom.File && explicitCue.Channel == custom.Channel &&
            explicitCue.CooldownMs == custom.CooldownMs && inherited.Name == fallback;

        var expected = SoundCatalog.Get(SoundCatalog.Has(request) ? request : fallback);
        var warning = SoundCatalog.Get("war_declared");
        if (expected.Name is null || warning.Name is null ||
            !SoundCatalog.GetChannel(expected.Channel).Independent ||
            !_audioChannels.TryGetValue(expected.Channel, out var player) ||
            !_audioChannels.TryGetValue(warning.Channel, out var alert) ||
            !TryRecording(expected, out var sound) ||
            !TryRecording(warning, out var alertSound)) return (routing, false, false, false);

        var queued = _strategicAudioQueue.Count;
        PlayStrategicCue(request);
        var playback = _lastCueAt.ContainsKey(expected.Name) && player.Playing == audible &&
            (!audible || player.Stream == sound);
        // Stop just this test voice, leaving the real clock and cooldown intact.
        // An accidental restart through the other name is now directly observable.
        player.Stop();
        PlayStrategicCue(expected.Name);
        var cooldown = expected.CooldownMs > 0 && !player.Playing;
        var uninterrupted = _strategicAudioQueue.Count == queued && alert.Playing == audible &&
            (!audible || alert.Stream == alertSound);
        return (routing, playback, cooldown, uninterrupted);
    }

    internal void VerificationPlayAudioCue(string cue) => PlayStrategicCue(cue);
    internal float VerificationAmbienceFocus() => _mapAmbience.CueFocusGain;
    internal void VerificationSuppressAmbience(bool suppressed) => _mapAmbience.AuditionSuppressed = suppressed;
    internal bool VerificationAmbienceSilent() => _mapAmbience.GetChildren().OfType<AudioStreamPlayer>()
        .All(player => player.VolumeDb <= -79);
    internal void VerificationShowAudioPreview(string id)
    {
        OpenMediaLibrary();
        SelectMedia(MediaLibraryCatalog.Find(id));
    }
    internal bool VerificationAudioPreviewPlaying(string id)
    {
        var entry = MediaLibraryCatalog.Find(id);
        if (entry is null) return false;
        var gain = SettingsCatalog.Number("volume_master") * SettingsCatalog.Number("volume_music");
        var expected = gain <= .0005f ? -80 : Mathf.LinearToDb(Mathf.Clamp(gain, 0, 1)) - 4 + entry.VolumeDb;
        return _mediaAudio.Playing && _mediaAudio.Stream is AudioStreamMP3 or AudioStreamOggVorbis &&
            System.Math.Abs(_mediaAudio.Stream.GetLength() - entry.DurationSeconds) < 1 &&
            Mathf.Abs(_mediaAudio.VolumeDb - expected) < .01f && _mediaSelected.Id == id &&
            _mediaSelected.Peaks is { Count: > 0 };
    }
    internal void VerificationCloseMusicLibrary() => CloseMediaLibrary();
    internal bool VerificationPreviewReleased() => _mediaAudio.Stream is null && _mediaVideo.Stream is null;
    internal void VerificationRefreshSoundtrackForPreview() => RefreshSoundtrackPlayer();
    internal bool VerificationPreviewRestarted(AudioStream previous) =>
        previous is not null && ReferenceEquals(previous, _mediaAudio.Stream) &&
        _mediaAudio.Playing && !_mediaAudio.StreamPaused && _mediaAudio.GetPlaybackPosition() < 1;
    internal bool VerificationPreviewMidpoint(bool paused) =>
        _mediaAudio.StreamPaused == paused &&
        System.Math.Abs((_mediaPausedSeek ?? _mediaAudio.GetPlaybackPosition()) - _mediaLength * .5) < 1;
}
