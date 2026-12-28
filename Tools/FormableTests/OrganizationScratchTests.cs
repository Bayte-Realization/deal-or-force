// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;

internal static class OrganizationScratchTests
{
    [TestSuite("--organization-scratch-only", IncludeInDefaultRun = false, Order = 3997,
        Description = "An initiative review releases old countries and can resume after another world starts")]
    public static void Run()
    {
        var clock = Campaign.StageOverdueOverride;
        var history = ScenarioHistory.Capture();
        try
        {
            var closed = CloseReview();
            // The new world has no proposals yet, so it cannot hide stale references
            // by repopulating the list with its own countries.
            var peer = OpenStream(1);
            var before = Stamp(peer);
            InternationalOrganizations.Tick(peer);
            Check(before == Stamp(peer), "the opening day of a second world stays unchanged");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Check(!closed.World.IsAlive && !closed.Member.IsAlive,
                "after a streamed restart the reviewing thread holds no former country");
            GC.KeepAlive(peer);

            Campaign.StageOverdueOverride = static () => true;
            var expected = Assembly();
            var staged = Assembly();
            InternationalOrganizations.Tick(expected);
            using var review = InternationalOrganizations.TickStages(staged).GetEnumerator();
            Check(review.MoveNext(), "a review pauses between assemblies");
            var other = OpenStream(365);
            var otherBefore = Stamp(other);
            InternationalOrganizations.Tick(other);
            while (review.MoveNext()) { }
            Check(Stamp(other) == otherBefore && Stamp(staged) == Stamp(expected),
                "two worlds on one thread keep independent initiative results and random streams");
        }
        finally
        {
            Campaign.StageOverdueOverride = clock;
            history();
        }
    }

    private static (ulong, long) Stamp(Campaign c) => (CampaignFingerprint.Of(c), c.Random.State);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference World, WeakReference Member) CloseReview()
    {
        var c = World(424, 365);
        var before = Stamp(c);
        InternationalOrganizations.Tick(c);
        Check(c.ActiveNations.Count == 3 && c.Organizations.Count == 0 && before == Stamp(c),
            "a quiet annual review leaves the three countries unchanged");
        return (new(c), new(c.Nations[1]));
    }

    private static Campaign OpenStream(int day)
    {
        using var buffer = new MemoryStream();
        var payload = SaveSystem.CampaignSave.Capture(World(425, day), "");
        SaveSystem.WriteBinary(buffer, payload, null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        return SaveSystem.ReadBinary(buffer).Restore(declarePeoples: false);
    }

    private static Campaign Assembly()
    {
        var c = World(426, 365);
        for (int i = 0; i < 6; i++)
            InternationalOrganizations.Seed(c, "Council " + i, "development", new[] { 0, 1, 2 });
        return c;
    }

    private static Campaign World(int seed, int day)
    {
        var c = new Campaign(seed);
        c.FeatureOverrides["organizations"] = true;
        c.Defines.AiMayFoundOrganizations = true;
        c.Defines.AiOrganizationWorldLimit = 12;
        for (int i = 0; i < 3; i++)
        {
            var n = new Nation { Id = i, Tag = "O" + i, Name = "Country " + i, MapIndex = 500 + i,
                Population = 1_000_000, Gdp = 100, Treasury = 20, Stability = .9f, OutputScale = 1 };
            c.Nations.Add(n);
            c.States.Add(new ScenarioState { MapIndex = 3001 + i, Id = "region_" + i, Name = "Region " + i,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = n.Population });
        }
        c.ConfigureSinglePlayer(0);
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
        return c;
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new Exception("Organization review " + detail);
        Console.WriteLine("PASS organization review " + detail);
    }
}
