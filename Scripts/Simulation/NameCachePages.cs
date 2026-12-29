// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// A campaign can gain one row at a time for centuries. Grow the table of references
/// without copying or doubling the much larger rows that hold name inputs.
/// </summary>
internal sealed class NameCachePages<T> where T : struct
{
    private const int PageSize = 64;
    private readonly List<T[]> _pages = new();
    private int _count;

    internal int Capacity => _pages.Count * PageSize;
    internal ref T this[int index] => ref _pages[index / PageSize][index % PageSize];

    internal void Prepare(int count, bool invalidate)
    {
        if (count == _count && !invalidate) return;
        int pages = (count + PageSize - 1) / PageSize;
        if (_pages.Count > pages) _pages.RemoveRange(pages, _pages.Count - pages);
        if (invalidate)
        {
            foreach (var page in _pages) Array.Clear(page);
        }
        else if (count < _count) ClearUnusedTail(count);

        _pages.EnsureCapacity(pages);
        while (_pages.Count < pages) _pages.Add(new T[PageSize]);
        _count = count;
    }

    private void ClearUnusedTail(int count)
    {
        int tail = count % PageSize;
        if (tail != 0) Array.Clear(_pages[^1], tail, PageSize - tail);
    }
}
