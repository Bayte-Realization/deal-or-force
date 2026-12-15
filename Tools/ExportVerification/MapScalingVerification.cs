using System;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal GlobePresentation VerificationGlobe => _globe;
}

public partial class ExportVerification
{
    private async Task VerifyMapScaling(DealOrForceGame game)
    {
        if (!HasIsolatedDocuments) throw new InvalidOperationException("Scaling checks require an isolated profile.");
        var world = game.VerificationWorld;
        world.ConfigureSinglePlayer((world.NationByTag("DEU") ?? world.Player).Id);
        game.VerificationSelectPlayerCountry();
        game.VerificationPause();
        await Wait(.5);
        var globe = game.VerificationGlobe;
        var viewport = game.VerificationTourViewport;
        var picture = (TextureRect)globe.FindChild("GlobePicture", true, false);
        var old = SettingsCatalog.Chosen("map_upscaling_mode");
        var oldScale = SettingsCatalog.Chosen("render_scale");
        var units = viewport.Size2DOverride;
        var output = viewport.Size;
        var renderer = RenderingServer.GetCurrentRenderingMethod();
        var gpu = RenderingServer.GetVideoAdapterName();
        GD.Print($"SCALING_DEVICE renderer={renderer} gpu={gpu} output={output} logical={units}");
        var config = SettingsCatalog.Of("map_upscaling_mode");
        Check(config is not null && config.Values.Contains("nis") && config.Values.Contains("xess"),
            "map scaling settings shipped");
        try
        {
            foreach (var id in new[] { "bilinear", "nis", "fsr", "fsr2", "dlss", "xess", "fsr3", "driver", "auto" })
            {
                var available = MapUpscaling.Supported(id, viewport);
                SettingsCatalog.Store("render_scale", "0.75");
                SettingsCatalog.Store("map_upscaling_mode", id);
                game.Call("ApplySetting", "map_upscaling_mode");
                await Wait(.45);
                var actual = globe.MapScalingPath;
                var expected = id == "driver" && available ? "native" :
                    !available || id == "auto" ? MapUpscaling.ForwardPlus ? "fsr" : "bilinear" : id;
                GD.Print($"SCALING id={id} available={available} path={actual} size={viewport.Size} scale={viewport.Scaling3DScale} mode_id={(long)viewport.Scaling3DMode}");
                Check(actual == expected && viewport.Size2DOverride == units, id + " path and logical coordinates");
                if (id == "xess" && available)
                {
                    var status = viewport.Call("get_xess_status").AsInt32();
                    Check(status is 3 or 4, $"Intel XeSS completed a frame on the map (status {status})");
                    await Capture("scaling-xess");
                }
                if (id == "nis" && available)
                {
                    Check(viewport.Size.X < output.X && viewport.Scaling3DScale == 1 &&
                        NisUpscaler.IsReady(picture.Material as ShaderMaterial), "NIS receives a reduced viewport once");
                    await Capture("scaling-nis");
                    globe.RenderScale = .5f;
                    await Wait(.4);
                    Check(viewport.Size.X == (output.X + 1) / 2 && viewport.Size2DOverride == units,
                        "half-size NIS keeps logical coordinates");
                    await Capture("scaling-nis-half");
                }
                else
                {
                    Check(picture.Material is null && viewport.Size == output, id + " restores full output");
                    if (available && id is "fsr" or "fsr2" or "bilinear" or "driver")
                        await Capture("scaling-" + id);
                }
            }
        }
        finally
        {
            SettingsCatalog.Store("render_scale", oldScale);
            SettingsCatalog.Store("map_upscaling_mode", old);
            game.Call("ApplySetting", "map_upscaling_mode");
        }
    }
}
