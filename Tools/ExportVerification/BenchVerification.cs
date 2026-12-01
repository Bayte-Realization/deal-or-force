using System;
using System.Globalization;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    /// <summary>`--verify-bench-only`: graphics time of three views of a paused world, then a watched world at speed 8. The same file in both builds under comparison.</summary>
    private async Task VerifyBench(DealOrForceGame game)
    {
        SettingsCatalog.Store("ui_shell", "new");
        game.Call("ApplySetting", "ui_shell");
        await Wait(.3);
        game.VerificationBeginObserving();
        await Wait(1.5);
        var viewport = game.VerificationBenchViewport();
        RenderingServer.ViewportSetMeasureRenderTime(viewport.GetViewportRid(), true);
        foreach (var (view, latitude, longitude, distance) in new[] { ("world", 45f, 30f, 12.5f), ("europe", 50f, 22f, 9f), ("near", 52.5f, 24f, 6.2f) })
        {
            game.VerificationFocusMap(latitude, longitude, distance);
            await Wait(4.0);
            var sum = 0.0; var count = 0;
            var until = Time.GetTicksMsec() + 4000;
            while (Time.GetTicksMsec() < until)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                sum += RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport.GetViewportRid());
                count++;
            }
            GD.Print(string.Format(CultureInfo.InvariantCulture, "BENCH gpu {0} {1:0.00}", view, sum / Math.Max(1, count)));
            await Capture("bench-" + view);
        }
        game.VerificationFocusMap(48f, 14f, 9f);
        await Wait(2.0);
        game.VerificationBenchSpeed(8);
        var seconds = float.TryParse(System.Environment.GetEnvironmentVariable("DOF_TOUR_SECONDS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var asked) ? asked : 120f;
        var day = game.VerificationWorld.ElapsedDays;
        var started = Time.GetTicksMsec();
        await Wait(seconds);
        var took = (Time.GetTicksMsec() - started) / 1000.0;
        GD.Print(string.Format(CultureInfo.InvariantCulture, "BENCH days {0} seconds {1:0.0} per_second {2:0.00}", game.VerificationWorld.ElapsedDays - day, took, (game.VerificationWorld.ElapsedDays - day) / took));
        GD.Print(string.Format(CultureInfo.InvariantCulture, "BENCH video_mb {0:0} private_mb {1:0}", Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576.0,
            System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / 1048576.0));
    }
}

public partial class DealOrForceGame
{
    internal void VerificationBenchSpeed(int speed) => SetSpeed(speed);
    internal SubViewport VerificationBenchViewport() => _globe.VerificationBenchViewport;
}

public sealed partial class GlobePresentation
{
    internal SubViewport VerificationBenchViewport => _viewport;
}
