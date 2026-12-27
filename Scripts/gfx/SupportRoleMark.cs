using System;
using System.Collections.Generic;

namespace DealOrForce;

/// <summary>
/// Distinguish formations that share a stock category icon. Each mark is a
/// permanent table entry so the plate cache can use its reference as a key.
/// The four category originals remain the gun, fighter, SAM and scout drone.
/// </summary>
internal sealed class SupportRoleMark
{
    internal readonly record struct Stroke(float X0, float Y0, float X1, float Y1, float Width, bool Brass = false);
    private readonly Stroke[] _strokes;
    private readonly string _icon;
    private readonly string _path;

    private SupportRoleMark(string icon, Stroke[] strokes)
    {
        _icon = icon;
        _path = $"res://game/gfx/interface/icons/icon_{icon}.png";
        _strokes = strokes;
    }

    internal ReadOnlySpan<Stroke> Strokes => _strokes;

    // A mod changing the ID, the declared icon or the resolved file keeps
    // its own art. The existing alpha-cutout path handles every other case.
    internal static SupportRoleMark Resolve(string type, string icon, string path) =>
        type is not null && Marks.TryGetValue(type, out var mark) && mark._icon == icon && mark._path == path
            ? mark : null;

    // Local 24x24 coordinates. The outer silhouette carries the role even at
    // the smallest zoom. Brass is secondary, never the only distinction.
    private static readonly Dictionary<string, SupportRoleMark> Marks = new(StringComparer.Ordinal)
    {
        // Three parallel tubes on a common carriage.
        ["mlrs_battalion"] = new("artillery",
        [
            new(2, 14, 9, 4, 3.4f), new(8, 14, 15, 4, 3.4f), new(14, 14, 21, 4, 3.4f),
            new(3, 20, 20, 20, 3.6f, true)
        ]),
        // Tall single projectile, a pair of tail fins and exhaust.
        ["strike_missile_brigade"] = new("artillery",
        [
            new(12, 2, 12, 15, 3.4f), new(12, 6, 12, 13, 6.4f),
            new(12, 10, 5, 17, 3.8f), new(12, 10, 19, 17, 3.8f), new(12, 19, 12, 22, 3, true)
        ]),
        // Straight attack wing with two engine nacelles.
        ["attack_aircraft_wing"] = new("air",
        [
            new(12, 3, 12, 20, 4.4f), new(2, 9, 22, 9, 3.7f),
            new(5, 7, 5, 13, 3.2f), new(19, 7, 19, 13, 3.2f), new(7, 20, 17, 20, 3.4f, true)
        ]),
        // A rotor and tail boom in profile.
        ["attack_helicopter_regiment"] = new("air",
        [
            new(6, 3, 21, 3, 3), new(14, 4, 14, 9, 3),
            new(13, 12, 18, 12, 8), new(10, 12, 3, 10, 3.5f),
            new(3, 10, 2, 7, 3), new(10, 20, 20, 20, 3, true)
        ]),
        // Flying wing with a cut-back trailing edge.
        ["strategic_bomber_regiment"] = new("air",
        [
            new(12, 4, 3, 18, 4.5f), new(12, 4, 21, 18, 4.5f),
            new(4, 17, 12, 12, 4.6f), new(20, 17, 12, 12, 4.6f), new(12, 6, 12, 16, 5)
        ]),
        // Four rotors and a central hub.
        ["strike_drone_group"] = new("drone",
        [
            new(5, 5, 19, 19, 3), new(5, 19, 19, 5, 3),
            new(4, 5, 6, 5, 6), new(18, 5, 20, 5, 6), new(4, 19, 6, 19, 6), new(18, 19, 20, 19, 6),
            new(12, 12, 12, 12, 5, true)
        ]),
        // Long, narrow airframe with forward wings and a V-tail.
        ["long_range_drone_group"] = new("drone",
        [
            new(5, 12, 22, 12, 3.3f), new(16, 12, 12, 2, 3.3f), new(16, 12, 12, 22, 3.3f),
            new(6, 12, 2, 6, 3, true), new(6, 12, 2, 18, 3, true)
        ])
    };
}
