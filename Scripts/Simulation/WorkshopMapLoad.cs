// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Threading;

namespace DealOrForce.Simulation;

/// <summary>
/// A detached draft uses two awaited workers. Carry ownership across their thread
/// switches, then drop the draft's scratch rasters and its published sea graph.
/// The returned map surface owns its own references to the cells it displays.
/// </summary>
internal sealed class WorkshopMapLoad : IDisposable
{
    private static readonly AsyncLocal<WorkshopMapLoad> Active = new();
    private readonly WorkshopMapLoad _parent = Active.Value;
    private readonly List<Action<WorkshopMapLoad>> _releases = new(4);
    private ProvinceTopology _map;
    private volatile bool _finished;

    internal WorkshopMapLoad() => Active.Value = this;
    internal static WorkshopMapLoad Current => Active.Value;

    internal bool HasAnotherReader()
    {
        var reader = Current;
        return reader is null || (reader != this && !reader._finished);
    }

    internal void Attach(Campaign world, ProvinceTopology map)
    {
        // AssignHomePorts may have published the sea even if a later phase fails.
        _map = map;
        world.AttachProvinceTopology(map);
    }

    internal void Publish<T>(RasterCache<T> cache, T value) where T : class
    {
        lock (_releases)
        {
            // A continuation that inherited this context must not replace a
            // newer map's data once its own operation has ended.
            if (_finished) return;
            cache.Store(value, this);
            if (value is not null) _releases.Add(cache.Release);
        }
    }

    public void Dispose()
    {
        lock (_releases)
        {
            if (_finished) return;
            _finished = true;
            Active.Value = _parent;
            foreach (var release in _releases) release(this);
        }
        SeaLanes.ReleaseFor(_map);
        _map = null;
    }
}

/// <summary>
/// Writers remain serialized by each catalogue. A reader outside the draft
/// adopts its raster. Releasing a draft never invalidates an adopted or newer
/// publication, even if a different task replaces it during disposal.
/// </summary>
internal sealed class RasterCache<T> where T : class
{
    private sealed record Entry(T Data, WorkshopMapLoad Owner);
    private Entry _published;

    internal T Value
    {
        get
        {
            var entry = Volatile.Read(ref _published);
            if (entry?.Owner is { } owner && owner.HasAnotherReader())
                Interlocked.CompareExchange(ref _published, new Entry(entry.Data, null), entry);
            return entry?.Data;
        }
        set
        {
            // Repairing a partially cached pair republishes both arrays.
            if (ReferenceEquals(Volatile.Read(ref _published)?.Data, value)) return;
            if (WorkshopMapLoad.Current is { } owner) owner.Publish(this, value);
            else Store(value, null);
        }
    }

    internal void Store(T data, WorkshopMapLoad owner) =>
        Volatile.Write(ref _published, data is null ? null : new Entry(data, owner));

    internal void Release(WorkshopMapLoad owner)
    {
        var entry = Volatile.Read(ref _published);
        if (entry?.Owner == owner) Interlocked.CompareExchange(ref _published, null, entry);
    }
}
