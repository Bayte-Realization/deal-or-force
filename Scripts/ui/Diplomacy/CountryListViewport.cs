// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Prefix heights of the sorted directory. Most scroll events only
/// need to locate the first row. Names that wrap update the estimate once.</summary>
internal sealed class CountryListViewport
{
    private const int Buffer = 4;
    private const float Gap = 2f, Minimum = 44f;
    private readonly Dictionary<int, float> _heights = new();
    private float[] _offsets = Array.Empty<float>();
    private float _width;
    private bool _dirty;

    internal void Reset()
    {
        _dirty = true;
        _heights.Clear();
    }

    internal void Measure(DiplomacyRow row)
    {
        float height = row.Select.Size.Y;
        if (row.Nation is null || height < Minimum || _heights.GetValueOrDefault(row.Nation.Id) == height) return;
        _heights[row.Nation.Id] = height;
        _dirty = true;
    }

    internal readonly record struct Slice(int First, int Count, float Head, float Tail);

    internal Slice Locate(Nation[] list, ScrollContainer scroll, bool touch, bool refresh)
    {
        var size = scroll.Size;
        if (_width != size.X)
        {
            _width = size.X;
            Reset();
        }
        int total = list.Length;
        if (refresh || _dirty || _offsets.Length <= total) Index(list, touch ? Minimum : 68f);
        int count = Math.Min(total, Math.Max(12, (int)Math.Ceiling(size.Y / (Minimum + Gap)) + Buffer * 2));
        int at = Array.BinarySearch(_offsets, 0, total + 1, (float)scroll.ScrollVertical);
        if (at < 0) at = ~at - 1;
        int first = Math.Clamp(at - Buffer, 0, total - count);
        float head = Math.Max(0, _offsets[first] - Gap);
        float tail = Math.Max(0, _offsets[total] - _offsets[first + count] - Gap);
        return new Slice(first, count, head, tail);
    }

    private void Index(Nation[] list, float estimate)
    {
        if (_offsets.Length <= list.Length) Array.Resize(ref _offsets, list.Length + 1);
        for (int i = 0; i < list.Length; i++)
            _offsets[i + 1] = _offsets[i] + _heights.GetValueOrDefault(list[i].Id, estimate) + Gap;
        _dirty = false;
    }
}
