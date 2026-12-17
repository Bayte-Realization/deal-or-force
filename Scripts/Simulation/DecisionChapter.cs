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
    private DecisionConsent _consent;
    private ChapterMandate _mandate;
    private string _seat = "";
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
                case "seat" when field.Value.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(field.Value.GetString()):
                    parsed._seat = field.Value.GetString().Trim();
                    break;
                case "mandate":
                    if (!ChapterMandate.TryRead(field.Value, out parsed._mandate))
                        issues.Add($"decision '{id}': invalid chapter mandate.");
                    break;
                case "consent":
                    if (!DecisionConsent.TryRead(field.Value, id, out parsed._consent))
                        issues.Add($"decision '{id}': invalid chapter consent rule.");
                    break;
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
        if (parsed._consent is not null && parsed._mandate is not null)
            issues.Add($"decision '{id}': choose either consent or mandate.");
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
        Availability.Verdict(c, n, _gate, out _) == AvailabilityVerdict.None &&
        (_seat.Length == 0 || ChapterMandate.HoldsSeat(c, n, _seat));

    internal int Wait(Campaign c, Nation n)
    {
        if (_wait == 0 || DecisionCatalog.Find(_after) is not { } opening) return 0;
        int started = n.DecisionAvailableDay[_after] - opening.CooldownDays;
        return Math.Max(0, _wait - (c.ElapsedDays - started));
    }

    internal bool HasConsent(Campaign c, Nation n) => _mandate is not null
        ? _mandate.Assess(c, n).Passed
        : _consent is null || _consent.Vote(c, n).Approved;

    public string WindowSummary(Campaign c, Nation n)
    {
        var deadline = Loc.Format("compact.until", _gate.Until.Value.ToString());
        if (_excludes.Length == 0 || DecisionCatalog.Find(_excludes) is not { } other ||
            !DecisionCatalog.Visible(c, n, other)) return deadline;
        return deadline + "\n" + Loc.Format("compact.closes", Loc.Get(other.Name));
    }

    public string ConsentSummary(Campaign c, Nation n) =>
        _mandate?.Summary(c, n) ?? _consent?.Summary(c, n) ?? "";
}

/// <summary>Read the current country and its earlier undertaking. A failed vote spends
/// nothing and stores nothing. The chosen measure alone goes into DecisionAvailableDay.</summary>
internal sealed record DecisionConsent(bool Estates, float Minimum, string Backing, float TaxLimit, float BackedMinimum)
{
    internal static bool TryRead(JsonElement body, string id, out DecisionConsent rule)
    {
        rule = null;
        if (body.ValueKind != JsonValueKind.Object) return false;
        string kind = "", backing = "";
        float? minimum = null, tax = null, backed = null;
        foreach (var field in body.EnumerateObject())
        {
            if (field.Name == "kind" && field.Value.ValueKind == JsonValueKind.String)
                kind = field.Value.GetString();
            else if (field.Name == "backing" && field.Value.ValueKind == JsonValueKind.String)
                backing = field.Value.GetString();
            else if (field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetSingle(out var value) &&
                     value is >= 0f and <= 1f)
            {
                switch (field.Name)
                {
                    case "min_stability": minimum = value; break;
                    case "max_tax": tax = value; break;
                    case "backed_stability": backed = value; break;
                    default: return false;
                }
            }
            else return false;
        }
        if (string.IsNullOrWhiteSpace(backing) || backing == id || minimum is null) return false;
        if (kind == "estates" && tax is not null && backed is null)
            rule = new(true, minimum.Value, backing, tax.Value, 0f);
        else if (kind == "districts" && tax is null && backed is not null && backed < minimum)
            rule = new(false, minimum.Value, backing, 0f, backed.Value);
        return rule is not null;
    }

    internal readonly record struct Ballot(int Yes, int Total, float Threshold, bool Backed, bool Towns, bool Landholders)
    {
        // With two estates, a strict majority requires both. An empty chamber cannot assent.
        internal int Needed => Total / 2 + 1;
        internal bool Approved => Yes >= Needed;
    }

    internal Ballot Vote(Campaign c, Nation n)
    {
        bool backed = n.DecisionAvailableDay.GetValueOrDefault(Backing) > c.ElapsedDays;
        if (Estates)
        {
            bool towns = n.TaxRate <= TaxLimit;
            bool landholders = backed || n.Stability >= Minimum;
            return new((towns ? 1 : 0) + (landholders ? 1 : 0), 2, Minimum, backed, towns, landholders);
        }

        float threshold = backed ? BackedMinimum : Minimum;
        int votes = 0, total = 0;
        foreach (var state in c.StatesOf(n))
        {
            if (state.Population <= 0) continue;
            total++;
            if (state.Stability >= threshold) votes++;
        }
        return new(votes, total, threshold, backed, false, false);
    }

    internal string Summary(Campaign c, Nation n)
    {
        var vote = Vote(c, n);
        if (Estates)
        {
            var towns = Loc.Format("estates.towns", vote.Towns ? "✓" : "×", Fmt.Percent(n.TaxRate), Fmt.Percent(TaxLimit));
            var land = vote.Backed ? Loc.Get("estates.audit") :
                Loc.Format("estates.land", vote.Landholders ? "✓" : "×", Fmt.Percent(n.Stability), Fmt.Percent(Minimum));
            return towns + "\n" + land;
        }
        if (vote.Total == 0) return Loc.Get("estates.empty");
        return Loc.Format("estates.districts", vote.Yes, vote.Total, vote.Needed, Fmt.Percent(vote.Threshold)) +
               (vote.Backed ? "\n" + Loc.Format("estates.backed", Fmt.Percent(Minimum)) : "");
    }
}
