using System;
using System.Globalization;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    /// <summary>
    /// The same mountains from the same heights, as the map alone draws them: the evidence a change to
    /// the relief is judged by. `--verify-relief-shots-only`, with `--relief-shots-label NAME` to keep
    /// two runs apart and any number of `--relief-shots-set key=value` for the settings under test.
    /// `--relief-shots-variants "name:uniform=1.5,other=2;name2:..."` photographs every view once per
    /// variant with those numbers given to the map's material, for tuning without a run each.
    /// </summary>
    private async Task CaptureReliefShots(DealOrForceGame game, string[] args)
    {
        if (!HasIsolatedDocuments)
            throw new InvalidOperationException("Relief shots store settings: they require an isolated documents profile.");
        var label = "relief";
        var variants = new System.Collections.Generic.List<(string Name, (string Uniform, float Value)[] Numbers)>();
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--relief-shots-label") label = args[i + 1];
            if (args[i] == "--relief-shots-variants")
                foreach (var variant in args[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = variant.Split(':', 2);
                    var numbers = new System.Collections.Generic.List<(string, float)>();
                    foreach (var number in (parts.Length > 1 ? parts[1] : "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                        numbers.Add((number.Split('=')[0], float.Parse(number.Split('=')[1], CultureInfo.InvariantCulture)));
                    variants.Add((parts[0], numbers.ToArray()));
                }
            if (args[i] != "--relief-shots-set") continue;
            var pair = args[i + 1].Split('=', 2);
            if (pair.Length != 2 || SettingsCatalog.Of(pair[0]) is not { } setting) { Check(false, "relief shots setting exists: " + args[i + 1]); continue; }
            if (setting.Kind == SettingKind.Toggle) SettingsCatalog.Store(pair[0], pair[1] == "true");
            else if (setting.Kind == SettingKind.Slider) SettingsCatalog.Store(pair[0], float.Parse(pair[1], CultureInfo.InvariantCulture));
            else SettingsCatalog.Store(pair[0], pair[1]);
        }
        game.VerificationApplyAtlasStyle();
        game.VerificationRenderWeather = false;
        var places = new[] { ("alps", 46.4f, 10.2f), ("himalaya", 29.5f, 84f), ("caucasus", 42.6f, 44.5f), ("andes", -17.5f, -68.5f) };
        var heights = new[] { ("near", 5.7f), ("mid", 7.4f), ("far", 11.5f) };
        foreach (var flat in new[] { false, true })
        foreach (var (place, latitude, longitude) in places)
        foreach (var (height, distance) in heights)
        {
            if (flat && height != "mid") continue;
            game.VerificationReliefCamera(flat, latitude, longitude, distance);
            await Wait(first: flat ? 2.5 : 2.2);
            DirAccess.MakeDirRecursiveAbsolute(_captureDirectory);
            if (variants.Count == 0) variants.Add(("", Array.Empty<(string, float)>()));
            foreach (var (variant, numbers) in variants)
            {
                foreach (var (uniform, value) in numbers) game.VerificationSetMapNumber(uniform, value);
                if (numbers.Length > 0) await Wait(first: .25);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = game.VerificationMapImage();
                var name = $"{label}{(variant.Length > 0 ? "_" + variant : "")}-{(flat ? "flat" : "globe")}-{place}-{height}.png";
                Check(image.SavePng(System.IO.Path.Combine(_captureDirectory, name)) == Error.Ok, "relief shot " + name);
            }
        }
    }

    private async Task Wait(double first, int frames = 4)
    {
        await Wait(first);
        for (var i = 0; i < frames; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
}

public sealed partial class DealOrForceGame
{
    internal void VerificationReliefCamera(bool flat, float latitude, float longitude, float distance)
    { CloseMapSelection(); _globe.SetFlatMap(flat); _globe.FocusOn(latitude, longitude, distance); }
    internal Image VerificationMapImage() => _globe.VerificationMapImage();
    internal void VerificationSetMapNumber(string uniform, float value) => _globe.VerificationSetMapNumber(uniform, value);
}

public sealed partial class GlobePresentation
{
    /// <summary>The map's own picture, without the interface over it.</summary>
    internal Image VerificationMapImage() => _viewport.GetTexture().GetImage();
    internal void VerificationSetMapNumber(string uniform, float value)
    { _globeMaterial.SetShaderParameter(uniform, value); WakeGlobeRendering(); }
}
