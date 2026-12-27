// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Numerics;
using DealOrForce;
using DealOrForce.Simulation.Kernels;
using Ink = DealOrForce.Simulation.Kernels.NativeRegionInk;

internal static class NativeRegionInkTests
{
    [TestSuite("--region-ink-only", IncludeInDefaultRun = false,
        Description = "Check ordered label collisions, motion, and unsupported native projection.")]
    public static void Check()
    {
        bool enabled = Ink.Enabled, missing = NativeKernelsLoader.SimulateUnavailableForTests;
        var view = new Ink.Frame
        {
            Right = Vector3.UnitX, Up = Vector3.UnitY, Back = Vector3.UnitZ, Front = -Vector3.UnitZ,
            RowX = Vector4.UnitX, RowY = Vector4.UnitY, RowW = Vector4.UnitW,
            Width = 1024, Height = 512, Near = .1f, Step = MapLabelPriority.DefaultFadeSpeed * .035f
        };
        CheckProjection(view);
        var labels = new Ink.Candidate[Ink.Limit];
        var output = new Ink.Placement[Ink.Limit];
        var taken = new Vector4[7];
        var reserved = new Vector4[taken.Length + labels.Length];
        var random = new Random(378243);
        try
        {
            Ink.Enabled = true;
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Require(!Ink.TryPlace(view, labels, taken, output), "absent module");
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
            if (!Ink.Available)
            {
                Require(Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") != "1", "require new kernel");
                Require(!Ink.TryPlace(view, labels, taken, output), "old library");
                return;
            }
            int total = 0;
            for (int run = 1; run <= 128; ++run)
            {
                var count = run % Ink.Limit + 1;
                for (int i = 0; i < taken.Length; i++)
                    taken[i] = new Vector4(random.Next(1024), random.Next(512), 44, 14);
                for (int i = 0; i < count; ++i)
                {
                    var x = random.Next(-32, 32) / 32f;
                    var y = random.Next(-16, 16) / 16f;
                    labels[i] = new Ink.Candidate
                    {
                        BottomLeft = new(x - .0625f, y - .03125f, -1), TopLeft = new(x - .0625f, y + .03125f, -1),
                        BottomRight = new(x + .0625f, y - .03125f, -1), TopRight = new(x + .0625f, y + .03125f, -1),
                        Previous = random.NextSingle(), Target = i % 4 == 0 ? 0f : .7f
                    };
                }
                Require(Ink.TryPlace(view, labels.AsSpan(0, count), taken, output), "native call");
                int used = taken.Length;
                taken.CopyTo(reserved, 0);
                for (int i = 0; i < count; i++)
                {
                    var item = labels[i];
                    var rect = new Vector4((item.BottomLeft.X + 1f) * 512 - 4, (1f - item.TopLeft.Y) * 256 - 4, 72, 24);
                    var target = item.Target;
                    for (int j = 0; j < used && target > 0f; j++)
                    {
                        var obstacle = reserved[j];
                        if (rect.X < obstacle.X + obstacle.Z && rect.Y < obstacle.Y + obstacle.W &&
                            rect.X + rect.Z > obstacle.X && rect.Y + rect.W > obstacle.Y) target = 0f;
                    }
                    if (target > 0f) reserved[used++] = rect;
                    var opacity = MapLabelPriority.StepOpacity(item.Previous, target, .035f);
                    if (output[i].Opacity != opacity || output[i].Target != target ||
                        (item.Target > 0 && output[i].Box != rect))
                        throw new Exception($"region ink trial {run} row {i} expected {rect} alpha={opacity}, " +
                            $"actual {output[i].Box} alpha={output[i].Opacity}");
                    total++;
                }
            }
            Console.WriteLine($"PASS region ink: {total} projected rows across 128 overlapping layouts");
            output[0].Target = 13;
            labels[^1].Previous = float.NaN;
            Require(!Ink.TryPlace(view, labels, taken, output) && output[0].Target == 13,
                "invalid last row cannot publish a valid prefix");
            Require(!Ink.TryPlace(view, labels, taken, output.AsSpan(1)), "short output");
        }
        finally
        {
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
            Ink.Enabled = enabled;
        }
    }

    private static void CheckProjection(Ink.Frame view)
    {
        Require(view.Project(new(.5f, .5f, -1), out var p) && p == new Vector2(768, 128),
            "orthographic viewport, y points down");
        Require(!view.Project(new(0, 0, -.05f), out _), "near-plane rejection");
        Require(view.Project(new(0, 0, -.1f), out _), "near plane itself is visible");
        view.RowW = -Vector4.UnitZ;
        view.Eye = new Vector3(.5f, 0, 0);
        Require(view.Project(new(1, .5f, -2), out var q) && q == new Vector2(640, 192),
            "perspective offsets are applied after testing the near plane");
        view.Eye = new Vector3(0, 0, -2);
        Require(!view.Project(new(0, 0, -2), out _), "zero homogeneous coordinate");
        Require(!view.Project(new(float.NaN, 0, -4), out _), "nonfinite projection");
        Console.WriteLine("PASS region ink: captured camera and degenerate projections");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new Exception("FAIL region ink: " + detail);
    }
}
