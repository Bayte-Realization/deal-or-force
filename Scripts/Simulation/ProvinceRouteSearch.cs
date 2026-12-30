// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>One BFS owns its stamps, parents and queue until the path has been copied.</summary>
internal sealed class ProvinceRouteSearch : IDisposable
{
    // No map, campaign or controller reference survives a search. Taking the
    // spare off the thread also isolates a nested query in a policy callback.
    [ThreadStatic] private static ProvinceRouteSearch _spare;
    private readonly int[] _stamp, _parent, _queue;
    private int _generation, _head, _tail;
    private Bounds _bounds;

    internal readonly record struct Bounds(int Origin, int Length);
    internal readonly record struct Edge(int From, int To);

    private ProvinceRouteSearch(Bounds bounds)
    {
        _stamp = new int[bounds.Length];
        _parent = new int[bounds.Length];
        _queue = new int[bounds.Length];
    }

    internal static ProvinceRouteSearch Start(Bounds bounds)
    {
        var search = _spare;
        _spare = null;
        if (search == null || search._stamp.Length < bounds.Length) search = new ProvinceRouteSearch(bounds);
        search.Reset(bounds);
        return search;
    }

    private void Reset(Bounds bounds)
    {
        if (_generation == int.MaxValue)
        {
            Array.Clear(_stamp);
            _generation = 0;
        }
        _generation++;
        _bounds = bounds;
        _head = _tail = 0;
        Visit(new(bounds.Origin, bounds.Origin));
    }

    public void Dispose()
    {
        if (_spare == null || _spare._stamp.Length < _stamp.Length) _spare = this;
    }

    internal bool Seen(int cell) => _stamp[cell] == _generation;
    internal void Remember(ProvinceTopology.ClosedSet set) => set.Save(_stamp, _generation, _bounds.Length);

    internal void Visit(Edge edge)
    {
        _stamp[edge.To] = _generation;
        _parent[edge.To] = edge.From;
        _queue[_tail++] = edge.To;
    }

    internal bool Take(out int current)
    {
        current = _head < _tail ? _queue[_head++] : 0;
        return current != 0;
    }

    // The search has ended. Reuse its fixed queue as reverse-path storage.
    // Invalidate each link as we walk it. A loop or stale link fails closed
    // before allocating a result or touching the caller's list.
    internal int[] Finish(int target, List<int> destination)
    {
        var count = 0;
        for (var cell = target; cell != _bounds.Origin; cell = _parent[cell])
        {
            if (cell <= 0 || cell >= _bounds.Length) return Array.Empty<int>();
            if (!Seen(cell)) return Array.Empty<int>();
            _stamp[cell] = 0;
            _queue[count++] = cell;
        }
        Array.Reverse(_queue, 0, count);
        if (destination == null) return _queue.AsSpan(0, count).ToArray();
        for (var i = 0; i < count; i++) destination.Add(_queue[i]);
        return Array.Empty<int>();
    }
}
