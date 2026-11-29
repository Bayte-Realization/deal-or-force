using System;
using System.IO;
using DealOrForce;

/// <summary>
/// The map's resolution while the camera moves: native wherever the machine holds its frames, fewer
/// pixels only on one that drops them, and always native again at rest.
/// </summary>
public static class MotionRenderScaleTests
{
    [TestSuite("--motion-render-scale-only", Order = 2746, IncludeInDefaultRun = true,
        Description = "Map resolution while the camera moves")]
    public static void Run()
    {
        NativeWhereFramesHold();
        StepsDownAndStops();
        ARestingMapBelowNative();
        NativeAtRest();
        OneHitchIsNotSlowness();
        ComesBackWhenItMay();
        KeptOnlyIfItHelps();
        LinesKeepTheirWidth();
        WiredIntoTheMap();
    }

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception("FAIL motion render scale: " + what);
        Console.WriteLine("PASS motion render scale: " + what);
    }

    private static void Move(MotionRenderScale scale, double seconds, double frame)
    {
        for (var t = 0.0; t < seconds; t += frame) scale.Frame(true, frame);
    }

    /// <summary>A card whose frame is so many seconds with every pixel, and fewer with fewer.</summary>
    private static void Draw(MotionRenderScale scale, double seconds, double native)
    {
        for (var t = 0.0; t < seconds;)
        {
            var frame = Math.Max(1.0 / 60.0, native * scale.Cap * scale.Cap);
            scale.Frame(true, frame);
            t += frame;
        }
    }

    private static void Rest(MotionRenderScale scale, double seconds, double frame = 1.0 / 30.0)
    {
        for (var t = 0.0; t < seconds; t += frame) scale.Frame(false, frame);
    }

    private static void NativeWhereFramesHold()
    {
        foreach (var frame in new[] { 1.0 / 60.0, 1.0 / 30.0, 0.0345 })
        {
            var scale = new MotionRenderScale();
            Move(scale, 20.0, frame);
            Check(scale.Cap == 1f, $"a camera moving at {1.0 / frame:0} FPS keeps every pixel");
        }
    }

    private static void StepsDownAndStops()
    {
        var scale = new MotionRenderScale();
        Move(scale, 0.10, 0.070);
        Check(scale.Cap == 1f, "two slow frames decide nothing");
        Move(scale, 1.2, 0.070);
        Check(scale.Cap < 1f, "a second of 70 ms frames costs pixels");
        Draw(scale, 20.0, 0.120);
        Check(Math.Abs(scale.Cap - MotionRenderScale.Floor) < 1e-6f && MotionRenderScale.Floor >= 0.65f,
            "and never fewer than two thirds of them each way: below that the map smears under the finger");
    }

    private static void ARestingMapBelowNative()
    {
        var scale = new MotionRenderScale { Rest = 0.85f };
        Move(scale, 0.45, 0.070);
        Check(scale.Cap < 0.84f, $"the first step of a map resting at 85 % really takes pixels away ({scale.Cap})");
    }

    private static void NativeAtRest()
    {
        var scale = new MotionRenderScale();
        Draw(scale, 2.0, 0.090);
        var moving = scale.Cap;
        Check(moving < 1f, "a card that needs 90 ms for every pixel is spared some");
        Rest(scale, MotionRenderScale.HoldSeconds * 0.5);
        Check(scale.Cap == moving, "a finger that pauses for a moment does not flash the resolution");
        Rest(scale, 0.5);
        Check(scale.Cap == 1f, "a camera at rest is drawn with every pixel");
        scale.Frame(true, 1.0 / 30.0);
        Check(Math.Abs(scale.Cap - moving) < 1e-6f, "the next gesture starts where the last one had to go");
    }

    private static void OneHitchIsNotSlowness()
    {
        var scale = new MotionRenderScale();
        for (var i = 0; i < 40; i++)
        {
            Move(scale, 1.0, 1.0 / 30.0);
            scale.Frame(true, 0.400);
        }
        Check(scale.Cap == 1f, "a hitch a second is a save or a treaty, not a slow card");
        foreach (var broken in new[] { double.NaN, double.PositiveInfinity, -1.0, 0.0 }) scale.Frame(true, broken);
        Check(scale.Cap == 1f, "a frame time that is no number changes nothing");
    }

    private static void ComesBackWhenItMay()
    {
        var scale = new MotionRenderScale();
        Draw(scale, 5.0, 0.090);
        Rest(scale, 1.0);
        var low = MotionRenderScale.Floor;
        for (var gesture = 0; gesture < 60; gesture++) { Move(scale, 4.0, 1.0 / 30.0); Rest(scale, 1.0); }
        scale.Frame(true, 1.0 / 30.0);
        Check(scale.Cap == 1f && low < 1f, "a phone that cooled down gets its pixels back");

        // A machine on the edge: every step up is slow again. It must not try in every gesture.
        var edge = new MotionRenderScale();
        Draw(edge, 5.0, 0.090);
        var changes = 0;
        var last = edge.Cap;
        for (var gesture = 0; gesture < 100; gesture++)
        {
            Rest(edge, 1.0);
            for (var t = 0.0; t < 4.0; t += 1.0 / 30.0)
            {
                edge.Frame(true, edge.Cap > MotionRenderScale.Floor + 0.01f ? 0.070 : 1.0 / 30.0);
                if (Math.Abs(edge.Cap - last) > 1e-6f) { changes++; last = edge.Cap; }
            }
        }
        Check(changes <= 24, $"a machine on the edge settles ({changes} changes in a hundred gestures)");
    }

    private static void KeptOnlyIfItHelps()
    {
        // The world thinks for 70 ms whatever the map costs: a blurred map would buy nothing.
        var scale = new MotionRenderScale();
        var fewer = 0.0;
        for (var t = 0.0; t < 60.0; t += 0.070)
        {
            scale.Frame(true, 0.070);
            if (scale.Cap < 1f) fewer += 0.070;
        }
        Check(fewer < 8.0, $"a slow world does not blur the map ({fewer:0.0} s of a minute below every pixel)");
        // The same machine, later limited by its card: the pixels may go then.
        Draw(scale, 200.0, 0.100);
        Check(scale.Cap < 1f, "and a slow card is spared pixels again, later");
    }

    private static void LinesKeepTheirWidth()
    {
        var shader = File.ReadAllText(Path.Combine(FindRepoRoot(), "game", "shaders", "globe_map.gdshader"));
        Check(shader.Contains("uniform float pixel_share = 1.0;", StringComparison.Ordinal) &&
              shader.Contains("vec2 uv_dx = dFdx(UV) * pixel_share;", StringComparison.Ordinal) &&
              shader.Contains("vec2 uv_dy = dFdy(UV) * pixel_share;", StringComparison.Ordinal),
            "the map measures a line in the pixels it rests with, however many it moves with");
        var idle = File.ReadAllText(Path.Combine(FindRepoRoot(), "Scripts", "gfx", "GlobeIdleRedraw.cs"));
        Check(idle.Contains("SetShaderParameter(\"pixel_share\"", StringComparison.Ordinal),
            "and is told how many that is whenever it changes");
    }

    private static void WiredIntoTheMap()
    {
        var root = FindRepoRoot();
        var setup = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobePresentation.Setup.cs"));
        var idle = File.ReadAllText(Path.Combine(root, "Scripts", "gfx", "GlobeIdleRedraw.cs"));
        Check(setup.Contains("UpdateMotionScale(", StringComparison.Ordinal) && idle.Contains("_motionScale", StringComparison.Ordinal),
            "the globe asks for its moving resolution every frame");
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "DealOrForce.csproj"))) return dir.FullName;
        throw new Exception("repository root not found");
    }
}
