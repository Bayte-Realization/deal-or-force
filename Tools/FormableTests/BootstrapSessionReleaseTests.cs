using System;
using System.IO;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation;

internal static class BootstrapSessionReleaseTests
{
    [TestSuite("--map-release-only", Order = 3272, IncludeInDefaultRun = false,
        Description = "A closed map and raster can die while published harbour data stays readable.")]
    public static void MapRelease()
    {
        CheckAndroidMenuReturn();
        var old = OpenTwoMaps();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        if (old.Map.IsAlive || old.Raster.IsAlive)
            throw new InvalidOperationException($"Map retained after exit: topology={old.Map.IsAlive}, raster={old.Raster.IsAlive}");
        Console.WriteLine("PASS closed map and cell raster collected");
        if (!ReferenceEquals(old.Read(), old.Ports))
            throw new InvalidOperationException("Published harbour table lost after map collection");
        Console.WriteLine("PASS previously published harbour data remains readable");
    }

    private static void CheckAndroidMenuReturn()
    {
        var normal = new DealOrForce.Platform.AndroidMenuMemory(12, 5000);
        if (normal.TryConsume(true, 12, 5399) || !normal.Pending ||
            !normal.TryConsume(true, 12, 5400) || normal.Pending || normal.TryConsume(true, 12, 6400))
            throw new InvalidOperationException("The menu must request at most one collection after settling.");

        var quickStart = new DealOrForce.Platform.AndroidMenuMemory(12, 5000);
        if (quickStart.TryConsume(false, 12, 5050) || quickStart.Pending || quickStart.TryConsume(true, 12, 5500))
            throw new InvalidOperationException("Starting a new campaign must cancel the menu collection.");

        var collected = new DealOrForce.Platform.AndroidMenuMemory(12, 5000);
        if (collected.TryConsume(true, 13, 5600) || collected.Pending || collected.TryConsume(true, 12, 5700))
            throw new InvalidOperationException("A full collection during the transition must consume the request.");
        Console.WriteLine("PASS Android menu requests once, skips a quick start and a completed full collection");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Map, WeakReference Raster, Func<SeaLanes.HarbourTable> Read, SeaLanes.HarbourTable Ports) OpenTwoMaps()
    {
        var campaign = ExclaveSupplyTests.Rack();
        var map = campaign.ProvinceMap;
        var cities = CityCatalog.ProvincesOf(map);
        if (!ReferenceEquals(cities, CityCatalog.ProvincesOf(map)) ||
            ReferenceEquals(cities, CityCatalog.ProvincesOf(map.CloneForOverrides())))
            throw new InvalidOperationException("City cache must distinguish two maps sharing a raster");
        _ = CityCatalog.ProvincesOf(map);
        Console.WriteLine("PASS city cache reuses the active map and distinguishes its clone");

        // Warm both the peace graph and the per-thread coastal index on the island fixture.
        _ = PeaceShape.CanAnchor(campaign, campaign.Nations[0], 1002);
        var ground = LongRangeMovement.GroundOf(campaign, 0);
        var type = new SupportTypeDefinition("probe", "Probe", SupportKind.Ground, "", 1, 0, 0, 0, 0, 0, 0, 1, 1)
            { Movement = SupportMoveMode.Land };
        _ = LongRangeMovement.Plan(ground, type, 1, 2, new(), new(), out _);
        var ports = SeaLanes.Harbours(map);
        var peer = ExclaveSupplyTests.Rack().ProvinceMap;
        var peerPorts = SeaLanes.Harbours(peer);
        SeaLanes.ReleaseFor(map);
        if (!ReferenceEquals(peerPorts, SeaLanes.PublishedHarbours(peer)?.Invoke()))
            throw new InvalidOperationException("Closing a different map unpublished the active harbour table");
        Console.WriteLine("PASS closing a different map leaves the active sea untouched");

        if (!ReferenceEquals(ports, SeaLanes.Harbours(map)))
            throw new InvalidOperationException("Lost the first map's sea on a switch");
        SeaLanes.ReleaseFor(map);
        if (SeaLanes.PublishedHarbours(map) is not null || !ReferenceEquals(ports, SeaLanes.Harbours(map)))
            throw new InvalidOperationException("A still-live map must recover its sea without a rebuild");
        Console.WriteLine("PASS a live owner can reuse the same harbour table after detachment");
        var read = SeaLanes.PublishedHarbours(map) ?? throw new InvalidOperationException("Missing harbour fixture");
        SeaLanes.ReleaseFor(map);
        return (new WeakReference(map), new WeakReference(map.CellToProvince), read, ports);
    }

    [TestSuite("--bootstrap-release-only", Order = 3270, IncludeInDefaultRun = false,
        Description = "2024 bootstrap, map and save capture must release a campaign without UI.")]
    public static void Run()
    {
        try
        {
            foreach (var phase in new[] { "world", "map", "prepare" })
            {
                var old = Open(phase);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                if (old.IsAlive)
                    throw new InvalidOperationException("2024 retains the previous campaign after " + phase);
                Console.WriteLine("PASS 2024 campaign released after " + phase);
            }
        }
        finally { ScenarioHistory.UseBase(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Open(string phase)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 20260830);
        if (phase != "world")
        {
            if (!ScenarioWorldCheck.AttachMap(c, out _))
                throw new InvalidOperationException("2024 session release map");
            c.ConfigureSinglePlayer(c.NationByTag("RUS").Id);
        }
        if (phase == "prepare")
        {
            // Exercise the snapshot, never commit it or touch a user's slot.
            _ = SaveSystem.Prepare(Path.Combine(Path.GetTempPath(), "dof-release-" + Guid.NewGuid().ToString("N")),
                "probe", c, "");
        }
        return new WeakReference(c);
    }
}
