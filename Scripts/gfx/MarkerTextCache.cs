using System;
using System.Collections.Generic;
using Godot;

namespace DealOrForce;

/// <summary>
/// The texts and colours of the map's markers, made once and kept. At speed 8 every battle badge and army
/// counter used to format its number and parse its nation's colour again many times a second; on a phone each
/// of those small strings is garbage the collector stops a frame for.
/// </summary>
internal static class MarkerTextCache
{
    private const int MaxCounts = 8192;
    private const int MaxColours = 2048;
    private static readonly Color Unparsed = new(-1f, -1f, -1f, -1f);
    private static readonly string[] Percents = BuildPercents();

    [ThreadStatic] private static Dictionary<long, string> _counts;
    [ThreadStatic] private static System.Globalization.CultureInfo _countsCulture;
    [ThreadStatic] private static Dictionary<string, Color> _colours;

    private static string[] BuildPercents()
    {
        var table = new string[101];
        for (var i = 0; i <= 100; i++) table[i] = i.ToString();
        return table;
    }

    /// <summary>A share as a whole percent: the text <c>$"{share * 100:0}"</c> gave, without making a string.</summary>
    internal static string Percent(float share)
    {
        var value = share * 100f;
        if (!float.IsFinite(value)) return value.ToString("0");
        var whole = MathF.Round(value, MidpointRounding.AwayFromZero);
        return whole is >= 0f and <= 100f ? Percents[(int)whole] : value.ToString("0");
    }

    /// <summary>An army counter's text: divisions alone when compact, otherwise divisions over thousands of men.</summary>
    internal static string ArmyCount(int divisions, int menTenths, bool compact)
    {
        // Men are never negative, so the compact counters take the one low half no full counter can have.
        var key = ((long)(uint)divisions << 32) | (compact || menTenths < 0 ? 0xFFFF_FFFFL : (uint)menTenths);
        if (!compact && menTenths < 0) return $"{divisions}\n{menTenths / 10f:0.#}k";
        var cache = _counts ??= new Dictionary<long, string>(256);
        // "4.5k" or "4,5k" follows the language; a change of language starts the table again.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (!ReferenceEquals(culture, _countsCulture))
        {
            cache.Clear();
            _countsCulture = culture;
        }
        if (cache.TryGetValue(key, out var text)) return text;
        if (cache.Count >= MaxCounts) cache.Clear();
        text = compact ? divisions.ToString() : $"{divisions}\n{menTenths / 10f:0.#}k";
        cache[key] = text;
        return text;
    }

    /// <summary><see cref="Color.FromString(string, Color)"/>, parsed once per colour string.</summary>
    internal static Color Colour(string hex, Color fallback)
    {
        if (string.IsNullOrEmpty(hex)) return fallback;
        var cache = _colours ??= new Dictionary<string, Color>(64, StringComparer.Ordinal);
        if (!cache.TryGetValue(hex, out var colour))
        {
            if (cache.Count >= MaxColours) cache.Clear();
            colour = Color.FromString(hex, Unparsed);
            cache[hex] = colour;
        }
        return colour == Unparsed ? fallback : colour;
    }
}
