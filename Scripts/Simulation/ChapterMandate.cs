using System;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>One assessment for AI, command validation and preview. No opinion is
/// stored here. A changed budget, a transferred district or a lost port takes
/// effect at the next assessment, without another pass over the world each day.</summary>
internal sealed record ChapterMandate(string Kind, float Threshold)
{
    internal static bool TryRead(JsonElement body, out ChapterMandate rule)
    {
        rule = null;
        if (body.ValueKind != JsonValueKind.Object) return false;
        string kind = null;
        float? threshold = null;
        foreach (var field in body.EnumerateObject())
        {
            if (field.Name == "kind" && kind is null && field.Value.ValueKind == JsonValueKind.String)
                kind = field.Value.GetString();
            else if (field.Name == "threshold" && threshold is null && field.Value.ValueKind == JsonValueKind.Number &&
                     field.Value.TryGetSingle(out var value) && value is >= 0f and <= 1f)
                threshold = value;
            else return false;
        }
        if (kind is not ("town_compact" or "double_majority") || threshold is null) return false;
        rule = new(kind, threshold.Value);
        return true;
    }

    // Political jurisdiction follows ownership. Temporary occupation alone
    // neither awards the charter to the occupier nor changes its electorate.
    internal static bool HoldsSeat(Campaign c, Nation n, string cityId)
    {
        if (c?.ProvinceMap is not { } map || n is null) return false;
        var index = CityCatalog.IndexOf(cityId);
        if (index < 0) return false;
        var provinces = CityCatalog.ProvincesOf(map);
        if (index >= provinces.Length) return false;
        var p = provinces[index];
        return p > 0 && p < map.ProvinceToState.Length &&
            c.StateByMapIndex(map.ProvinceToState[p]) is { Unclaimed: false } region &&
            region.NationMapIndex == n.MapIndex;
    }

    internal readonly record struct Result(bool Passed, int Votes, int Total,
        long Residents, long Population, EstateCouncil Council);

    internal Result Assess(Campaign c, Nation n)
    {
        if (Kind == "town_compact")
        {
            if (!EstateCouncil.Active(c)) return default;
            var council = EstateCouncil.Read(n);
            // The towns sign with either of the other two estates.
            bool passed = council.Towns >= Threshold &&
                (council.Landholders >= Threshold || council.Clergy >= Threshold);
            return new(passed, 0, 0, 0, 0, council);
        }

        int votes = 0, total = 0;
        long yes = 0, population = 0;
        foreach (var region in c.StatesOf(n))
        {
            if (region.Population <= 0 || region.Unclaimed) continue;
            total++;
            population += region.Population;
            if (!(region.Stability >= Threshold)) continue;
            votes++;
            yes += region.Population;
        }
        return new(votes > total / 2 && yes > population / 2, votes, total, yes, population, default);
    }

    internal string Summary(Campaign c, Nation n)
    {
        var result = Assess(c, n);
        if (Kind == "town_compact")
        {
            if (!EstateCouncil.Active(c)) return Loc.Get("estates.empty");
            string Mark(string label, float value) =>
                $"{(value >= Threshold ? "✓" : "×")} {Loc.Get(label)} {Fmt.Percent(value)}";
            return Loc.Format("compact.signatures", Fmt.Percent(Threshold)) + "\n" +
                Mark("court.towns", result.Council.Towns) + " · " +
                Mark("court.land", result.Council.Landholders) + " · " +
                Mark("court.clergy", result.Council.Clergy);
        }
        if (result.Total == 0) return Loc.Get("estates.empty");
        return Loc.Format("compact.votes", Fmt.Percent(Threshold), result.Votes, result.Total,
            Fmt.Percent((float)((double)result.Residents / result.Population)),
            result.Votes > result.Total / 2 ? "✓" : "×", result.Residents > result.Population / 2 ? "✓" : "×");
    }
}
