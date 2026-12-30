// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;

namespace DealOrForce;

/// <summary>Reserve one screen-space square per full capital mark. Neighbouring
/// squares can only meet in the current cell or one of its eight neighbours.</summary>
internal sealed class CapitalSpacing
{
    private readonly Dictionary<(int, int), (Vector2 Low, Vector2 High)> _occupied = new();
    private float _gap;
    internal bool Enabled => _gap >= 5f;

    internal void Reset(float range, bool touch)
    {
        _occupied.Clear();
        float detail = Math.Clamp((range - .52f) / .86f, 0f, 1f);
        _gap = (touch ? 32f : 27f) * detail;
    }

    // Pinned seats are inserted first. Co-located pins share a reservation,
    // never a single mark. The other seats follow the authored city order.
    internal bool Accept(Vector2 point, bool pinned)
    {
        if (!Enabled) return true;
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) return true;
        int x = (int)MathF.Floor(point.X / _gap), y = (int)MathF.Floor(point.Y / _gap);
        if (!pinned && Crowded(x, y, point)) return false;
        var half = new Vector2(_gap);
        var key = (x, y);
        var low = point - half;
        var high = point + half;
        if (_occupied.TryGetValue(key, out var prior))
        {
            low = Vector2.Min(low, prior.Low);
            high = Vector2.Max(high, prior.High);
        }
        _occupied[key] = (low, high);
        return true;
    }

    private bool Crowded(int x, int y, Vector2 point)
    {
        for (int row = y - 1; row <= y + 1; ++row)
        for (int col = x - 1; col <= x + 1; ++col)
            if (_occupied.TryGetValue((col, row), out var box) && Inside(point, box)) return true;
        return false;
    }

    private static bool Inside(Vector2 point, (Vector2 Low, Vector2 High) box) =>
        point.X > box.Low.X && point.X < box.High.X && point.Y > box.Low.Y && point.Y < box.High.Y;
}
