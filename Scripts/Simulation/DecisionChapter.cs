using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// A dated choice within a country's story. The existing per-country cooldown
/// records the choice in saves and replays. It spans the full historical window
/// so that normal pruning cannot reopen a mutually exclusive branch.
/// </summary>
public sealed class DecisionChapter
{
    private readonly AvailabilityRule _gate = new();
    private string _after = "", _excludes = "";
    private int _wait;
    private DecisionChapter() { }

    internal bool CoversWindow(int days) =>
        days > (long)_gate.Until.Value.DayNumber - _gate.From.Value.DayNumber;

    internal static bool TryRead(string id, JsonElement json, List<string> errors, out DecisionChapter chapter)
    {
        chapter = null;
        if (json.ValueKind == JsonValueKind.Null) return true;
        var parsed = new DecisionChapter();
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("available", out var gate))
        {
            errors?.Add($"decision '{id}': chapter needs an available block.");
            return false;
        }
        var issues = new List<string>();
        parsed._gate.Apply(gate, $"decision '{id}' chapter", issues);
        foreach (var field in json.EnumerateObject())
        {
            switch (field.Name)
            {
                case "available": break;
                case "after" or "excludes" when field.Value.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(field.Value.GetString()) && field.Value.GetString() != id:
                    if (field.Name == "after") parsed._after = field.Value.GetString();
                    else parsed._excludes = field.Value.GetString();
                    break;
                case "wait_days" when field.Value.ValueKind == JsonValueKind.Number &&
                    field.Value.TryGetInt32(out int wait) && wait is >= 0 and <= 36500:
                    parsed._wait = wait;
                    break;
                default: issues.Add($"decision '{id}': invalid chapter field '{field.Name}'."); break;
            }
        }
        if (parsed._wait > 0 && parsed._after.Length == 0 ||
            parsed._after.Length > 0 && parsed._after == parsed._excludes)
            issues.Add($"decision '{id}': invalid chapter prerequisites.");
        if (parsed._gate.From is not { } from || parsed._gate.Until is not { } until || from.DayNumber > until.DayNumber)
            issues.Add($"decision '{id}': chapter requires ordered from and until dates.");
        if (issues.Count > 0) { errors?.AddRange(issues); return false; }
        chapter = parsed;
        return true;
    }

    internal bool Visible(Campaign c, Nation n) =>
        c is not null && n is not null &&
        (_excludes.Length == 0 || !n.DecisionAvailableDay.ContainsKey(_excludes)) &&
        (_after.Length == 0 || n.DecisionAvailableDay.ContainsKey(_after) && DecisionCatalog.Find(_after) is not null) &&
        Availability.Verdict(c, n, _gate, out _) == AvailabilityVerdict.None;

    internal int Wait(Campaign c, Nation n)
    {
        if (_wait == 0 || DecisionCatalog.Find(_after) is not { } opening) return 0;
        int started = n.DecisionAvailableDay[_after] - opening.CooldownDays;
        return Math.Max(0, _wait - (c.ElapsedDays - started));
    }
}
