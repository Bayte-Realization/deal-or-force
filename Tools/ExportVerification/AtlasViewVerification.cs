using Godot;
using System;
using System.Threading.Tasks;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ExportVerification
{
    // Camera positions shared by the desktop and phone comparison. Never edit a player's settings.
    private async Task VerifyAtlasView(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        var world = game.VerificationWorld;
        world.AccessGate.EnterWrite();
        try { world.FinishStep(); world.ConfigureSinglePlayer(world.NationByTag("TUR").Id); }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationSelectPlayerCountry();
        var globe = game.VerificationGlobe;
        globe.CountryLabelsEnabled = true;
        game.VerificationRenderWeather = false;
        globe.FogOfWarActive = false;
        await Wait(.6);
        var before = CampaignFingerprint.Of(world);
        GD.Print($"ATLAS_VIEW mode={MapLook.Mode()} size={globe.Size}");
        var views = new (string Name, bool Flat, float Lat, float Lon, float Distance)[]
        {
            ("straits", false, 40.85f, 28.7f, 5.2f),
            ("straits-flat", true, 40.85f, 28.7f, 5.2f),
            ("aegean", false, 39.05f, 26.9f, 6.1f),
            ("alps", false, 46f, 10.1f, 5.62f),
            ("north-africa", false, 28f, 8f, 9.8f),
            ("europe", false, 47f, 16f, 15.8f),
            ("japan", false, 36.2f, 138.5f, 5.8f)
        };
        foreach (var v in views)
        {
            game.VerificationContinuityView(v.Flat, v.Lat, v.Lon, v.Distance);
            await Wait(.75);
            await Capture("atlas-" + v.Name);
        }
        // Start after capture readback, not in the frame paying for it.
        await Wait(.45);
        var times = new double[96];
        ulong t = Time.GetTicksUsec();
        for (int i = 0; i < times.Length; i++)
        {
            float shift = (i <= 48 ? i : 96 - i) * .035f;
            game.VerificationContinuityView(false, 40.85f, 28.7f + shift, 5.2f);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            ulong now = Time.GetTicksUsec();
            times[i] = (now - t) / 1000d;
            t = now;
        }
        Array.Sort(times);
        GD.Print(FormattableString.Invariant($"ATLAS_VIEW pan={times.Length} median_ms={times[48]:0.00} p95_ms={times[91]:0.00} max_ms={times[^1]:0.00}"));
        Check(CampaignFingerprint.Of(world) == before, "Atlas camera and style comparison leaves the campaign untouched");
    }
}
