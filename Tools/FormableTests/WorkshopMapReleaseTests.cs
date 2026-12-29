// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DealOrForce.Simulation;

internal static class WorkshopMapReleaseTests
{
    internal static void Run()
    {
        PartialHit().GetAwaiter().GetResult();
        SharedReads().GetAwaiter().GetResult();
        LateContinuation().GetAwaiter().GetResult();
        CancelledDraft();
        FailedExport();
        var old = ClosedDraft();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(!old.Map.IsAlive, "Draft topology pinned after closing");
        Check(!old.Raster.IsAlive, "Draft cells pinned after closing");
        Console.WriteLine("PASS detached workshop releases its own rasters and sea graph");
    }

    private static async Task PartialHit()
    {
        var control = new RasterCache<ushort[]> { Value = new ushort[] { 1 } };
        var states = new RasterCache<ushort[]>();
        var existing = control.Value;
        using (new WorkshopMapLoad())
        {
            await Task.Run(() =>
            {
                control.Value = existing;
                states.Value = new ushort[] { 2 };
            });
            Check(await Task.Run(() => states.Value[0] == 2), "Lost the first worker's grid");
        }
        Check(ReferenceEquals(existing, control.Value), "Dropped the existing half of a repaired pair");
        Check(states.Value is null, "Retained the new half of a repaired pair");
    }

    private static async Task SharedReads()
    {
        var reused = new RasterCache<bool[]>();
        var replaced = new RasterCache<byte[]>();
        var peer = new byte[] { 3 };
        using (new WorkshopMapLoad())
        {
            reused.Value = new[] { true };
            replaced.Value = new byte[] { 1 };
            Task reader;
            using (ExecutionContext.SuppressFlow())
                reader = Task.Run(() =>
                {
                    Check(reused.Value[0], "Parallel reader lost its water layer");
                    replaced.Value = peer;
                });
            await reader;
        }
        Check(reused.Value is not null, "Dropped a raster adopted by another reader");
        Check(ReferenceEquals(replaced.Value, peer), "Dropped a peer's newer publication");
    }

    private static void CancelledDraft()
    {
        var cache = new RasterCache<byte[]>();
        using var outer = new WorkshopMapLoad();
        try
        {
            using var load = new WorkshopMapLoad();
            cache.Value = new byte[] { 1 };
            throw new OperationCanceledException();
        }
        catch (OperationCanceledException) { }
        Check(cache.Value is null, "Cancelled read left a raster published");
        Check(WorkshopMapLoad.Current == outer, "Nested load did not restore its caller");
    }

    private static async Task LateContinuation()
    {
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = new RasterCache<byte[]>();
        Task late;
        using (new WorkshopMapLoad())
            late = Task.Run(async () =>
            {
                await resume.Task;
                _ = cache.Value;
                cache.Value = new byte[] { 1 };
            });
        using (new WorkshopMapLoad())
        {
            var peer = new byte[] { 2 };
            cache.Value = peer;
            resume.SetResult();
            await late;
            Check(ReferenceEquals(cache.Value, peer), "An old worker replaced a newer raster");
        }
        Check(cache.Value is null, "An old worker adopted a newer draft's raster");
    }

    private static void FailedExport()
    {
        var world = ExclaveSupplyTests.Rack();
        var map = world.ProvinceMap.CloneForOverrides();
        var failure = new InvalidOperationException("Failed export");
        try
        {
            using var load = new WorkshopMapLoad();
            load.Attach(world, map);
            throw failure;
        }
        catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { }
        Check(SeaLanes.PublishedHarbours(map) is null, "Failed export left the draft sea active");
        Check(WorkshopMapLoad.Current is null, "Failed export kept the draft scope");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Map, WeakReference Raster) ClosedDraft()
    {
        var world = ExclaveSupplyTests.Rack();
        var map = world.ProvinceMap.CloneForOverrides();
        const string id = "map_draft_release";
        ScenarioMapDraft draft;
        ScenarioMapSurface surface;
        string before;
        using (var load = new WorkshopMapLoad())
        {
            load.Attach(world, map);
            Check(SeaLanes.PublishedHarbours(map) is not null, "Missing draft sea");
            draft = new ScenarioMapDraft(SaveSystem.ExportScenarioJson(world, id), map.ProvinceCount, id);
            before = draft.Export();
            surface = ScenarioMapSurface.FromTopology("test", map);
        }
        Check(SeaLanes.PublishedHarbours(map) is null, "Draft sea remains active");
        Check(ReferenceEquals(surface.Grid.Cells, map.CellToProvince), "Editor lost its grid");
        var after = draft.Export();
        Check(before == after, "Releasing rasters changed the editable scenario");
        _ = new ScenarioMapDraft(after, map.ProvinceCount, id);
        return (new WeakReference(map), new WeakReference(surface.Grid.Cells));
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
