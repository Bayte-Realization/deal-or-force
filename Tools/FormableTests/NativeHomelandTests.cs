// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class NativeHomelandTests
{
    private const int Day = 120 * 365;
    private const int Origin = 9001;

    [TestSuite("--native-homeland-only", IncludeInDefaultRun = false,
        Description = "Title chronology across integration, fading, cuts, renunciation and suspended edits.")]
    public static void Run()
    {
        bool enabled = NativeKernelsLoader.EnableHomelandReview;
        bool missing = NativeKernelsLoader.SimulateUnavailableForTests;
        var overdue = Campaign.StageOverdueOverride;
        try
        {
            NativeKernelsLoader.EnableHomelandReview = true;
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            bool available = NativeHomelandReview.Available(out _);
            if (Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") == "1")
                Check(available, NativeKernelsLoader.Diagnostic);
            NativeKernelsLoader.SimulateUnavailableForTests = true;
            Check(!NativeHomelandReview.Available(out _), "module guard lost after lookup");
            NativeKernelsLoader.SimulateUnavailableForTests = false;
            foreach (var scenario in Enum.GetValues<Case>())
            {
                var reference = Exercise(scenario, false, false);
                var actual = Exercise(scenario, true, available && scenario != Case.Overflow);
                Check(reference.AsSpan().SequenceEqual(actual), "world or chronicle differs for " + scenario);
            }
            Suspended();
            Console.WriteLine($"PASS homeland native={available}, tenure, titles, cuts, aliases and fallback. " +
                NativeKernelsLoader.Diagnostic);
        }
        finally
        {
            NativeKernelsLoader.EnableHomelandReview = enabled;
            NativeKernelsLoader.SimulateUnavailableForTests = missing;
            Campaign.StageOverdueOverride = overdue;
        }
    }

    private enum Case { Accepted, Calendar, Calm, Fade, Overflow }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("native homelands: " + message);
    }

    private static Campaign World(Case scenario)
    {
        var c = new Campaign(4055);
        DomesticCrisesTests.Day(c, Day);
        c.Defines.HomelandIntegrationOwnShare = scenario == Case.Calendar ? 0f : 1.01f;
        c.Defines.HomelandFadeOwnShare = 1.01f;
        for (int i = 0; i < 520; i++)
            c.AddNation(new Nation
            {
                Tag = i == 1 ? "Река" : "Q" + i, MapIndex = i + 1,
                Population = i < 300 ? 10_000 : 0
            });
        c.Nations[6].Movement = new MovementState();
        for (int i = 1; i <= 520; i++)
            c.States.Add(new ScenarioState
            {
                Id = "reg" + i, Name = "Place " + i, NationId = "Q0", MapIndex = i, NationMapIndex = 1,
                TrackedOwnerMapIndex = 1, Population = i is 30 or 60 or 90 or 120 ? 1000 : 0,
                Radicalism = .85f
            });
        c.States[29].TrackedOwnerMapIndex = 0;
        c.States[59].TrackedOwnerMapIndex = 12;
        var region = c.States[89];
        region.ParentMapIndex = Origin;
        region.PopulationGroups.Add(new PopulationGroup { Culture = "locals", Size = 1000 });
        c.States[119].ParentMapIndex = Origin;
        c.States[119].AcceptanceOf = 99;
        c.States[119].Acceptance = 1f;
        Configure(c, region, scenario);
        c.Population.BindAndImportFromStates(c.States);
        return c;
    }

    private static void Configure(Campaign c, ScenarioState region, Case scenario)
    {
        if (scenario == Case.Accepted)
        {
            region.OwnerSinceDay = Day - 3;
            region.AcceptanceOf = 0;
            region.Acceptance = 1;
        }
        if (scenario == Case.Calendar) region.OwnerSinceDay = Day - 25 * 365;
        if (scenario == Case.Calm)
        {
            region.OwnerSinceDay = Day - 50 * 365;
            region.Radicalism = MathF.BitDecrement(c.Defines.HomelandIntegrationCalmRadicalism);
        }
        if (scenario is not (Case.Fade or Case.Overflow)) return;
        region.OwnerSinceDay = Day - 60 * 365;
        region.CoreTags.AddRange(new[] { "река", "РЕКА", "q3", "q4", "Q6" });
        region.Claims.Add("рЕкА");
        c.Homelands[0] = new() { region.MapIndex };
        c.Homelands[1] = new() { Origin, Origin, region.MapIndex, 12345 };
        c.Homelands[2] = new() { Origin };
        c.Nations[3].RenouncedTerritoryOrigins.Add(Origin);
        c.States[4].NationId = c.Nations[2].Tag;
        c.States[4].NationMapIndex = c.Nations[2].MapIndex;
        c.States[4].ParentMapIndex = Origin;
        c.States[4].Population = 320;
        if (scenario == Case.Overflow)
            for (int i = 10; i < 295; i++) c.Homelands[i] = new() { Origin };
    }

    private static byte[] Exercise(Case scenario, bool enabled, bool expectedNative)
    {
        NativeKernelsLoader.EnableHomelandReview = enabled;
        var c = World(scenario);
        HomelandIntegration.Tick(c);
        Check((HomelandIntegration.NativeReviews(c) != 0) == expectedNative, "unexpected path for " + scenario);
        Check(c.States[29].OwnerSinceDay == -1 && c.States[59].OwnerSinceDay == Day, "tenure");
        Check(c.HomelandChanges > 0, "missing title update");
        if (scenario == Case.Fade) VerifyFade(c);
        var region = c.States[89];
        region.NationMapIndex = c.Nations[5].MapIndex;
        region.NationId = c.Nations[5].Tag;
        c.InvalidateStateIndex();
        HomelandIntegration.Tick(c);
        Check(region.OwnerSinceDay == Day && region.TrackedOwnerMapIndex == 6, "same-day transfer");
        return Capture(c);
    }

    private static void VerifyFade(Campaign c)
    {
        var region = c.States[89];
        Check(c.Homelands[1].SequenceEqual(new[] { 12345 }), "duplicate entries survived");
        Check(region.Claims.Count(tag => tag.Equals("Река", StringComparison.OrdinalIgnoreCase)) == 1,
            "a spelling variant duplicated a claim");
        Check(c.Homelands[2].Contains(Origin), "a claimant still holds another piece");
        Check(region.CoreTags.SequenceEqual(new[] { "q3", "Q6" }), "renunciation or movement");
        Check(c.Chronicle.Entries.Select(e => e.ActorId).SequenceEqual(new[] { 1, 4 }), "claimant order");
    }

    private static void Suspended()
    {
        var c = World(Case.Fade);
        NativeKernelsLoader.EnableHomelandReview = true;
        Campaign.StageOverdueOverride = () => true;
        using var step = HomelandIntegration.TickStages(c).GetEnumerator();
        Check(step.MoveNext(), "expected suspension");
        c.Nations[1].RenouncedTerritoryOrigins.Add(Origin);
        while (step.MoveNext()) { }
        Check(c.Homelands[1].Contains(Origin) && HomelandIntegration.NativeReviews(c) == 0,
            "read a stale title through a pause");
    }

    private static byte[] Capture(Campaign c)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(c.Random.State);
        writer.Write(c.HomelandChanges);
        writer.Write(c.StrategicRevision);
        foreach (var (id, entries) in c.Homelands)
        {
            writer.Write(id);
            writer.Write(entries.Count);
            foreach (int map in entries) writer.Write(map);
        }
        foreach (var region in c.States)
        {
            writer.Write(region.TrackedOwnerMapIndex);
            writer.Write(region.OwnerSinceDay);
            writer.Write(region.CoreTags.Count);
            foreach (var tag in region.CoreTags) writer.Write(tag);
            writer.Write(region.Claims.Count);
            foreach (var tag in region.Claims) writer.Write(tag);
        }
        foreach (var entry in c.Chronicle.Entries)
        {
            writer.Write(entry.Sequence);
            writer.Write(entry.Day);
            writer.Write(entry.Kind);
            writer.Write(entry.ActorId);
            writer.Write(entry.TargetId);
            writer.Write(entry.Place);
        }
        return output.ToArray();
    }
}
