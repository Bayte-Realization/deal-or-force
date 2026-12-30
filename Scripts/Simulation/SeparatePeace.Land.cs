// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

/// <summary>Each side has a separate limit for its concessions to all recipients, before diplomatic offsets.</summary>
internal readonly record struct SeparateLandSize(long SquareMetres, long People)
{
    internal const int Limit = 100;
    private const long Unit = 1_000_000_000_000L;

    // 40 people per km² plus residents. Round only once, after all regions and recipients.
    private Int128 Cost => 40 * (Int128)SquareMetres + (Int128)People * 1_000_000;
    internal int Points => (int)Int128.Min(int.MaxValue, (Cost + Unit - 1) / Unit);
    internal bool Over => Cost > Limit * Unit;
    internal double Km2 => SquareMetres / 1_000_000d;

    internal SeparateLandSize Add(SeparateLandSize part) =>
        new(SquareMetres + part.SquareMetres, People + Math.Min(long.MaxValue - People, part.People));
}

/// <summary>Immutable raster geometry only. State membership, people and title are read anew per draft.</summary>
internal static class SeparateLandArea
{
    private static readonly ConditionalWeakTable<ProvinceTopology, long[]> Areas = new();
    internal static long[] For(ProvinceTopology map) => Areas.GetValue(map, Measure);

    private static long[] Measure(ProvinceTopology map)
    {
        var areas = new long[map.ProvinceCount + 1];
        // Small local and test boards lack a world scale. Their residents still count.
        if (map.Width < ProvinceTopology.WorldRasterWidth || map.Height <= 0) return areas;
        var grid = map.CellToProvince;
        for (int y = 0, index = 0; y < map.Height; y++)
        {
            long cell = CellArea((map.Width, map.Height), y);
            for (int x = 0; x < map.Width; x++, index++)
                areas[grid[index]] += cell;
        }
        return areas;
    }

    // Spherical band between two parallel circles. Decimal arithmetic makes cell rounding
    // independent of platform libm. Only one weight per row, never per cell or per quote.
    internal static long CellArea((int Width, int Height) raster, int row)
    {
        const decimal pi = 3.1415926535897932384626433833m;
        const decimal radius = 6_371_000m;
        decimal half = pi / (2m * raster.Height);
        int y = Math.Min(row, raster.Height - 1 - row);
        decimal band = Sin(half) * Sin((2m * y + 1m) * half);
        return (long)decimal.Round(4m * pi * radius * radius / raster.Width * band);
    }

    private static decimal Sin(decimal x)
    {
        decimal sum = x, term = x;
        for (int n = 2; n <= 26; n += 2)
        {
            term *= -x * x / (n * (n + 1));
            sum += term;
        }
        return sum;
    }
}

/// <summary>Do not net a demand against the author's own concessions. Show the failing side first.</summary>
internal readonly record struct SeparateLandExchange(SeparateLandSize Asked, SeparateLandSize Offered)
{
    internal bool ShowOffer => !Asked.Over && (Offered.Over || (Asked == default && Offered != default));
    internal SeparateLandSize Shown => ShowOffer ? Offered : Asked;
    internal bool Over => Asked.Over || Offered.Over;
}

/// <summary>Each partial state uses the same rural cells and urban weights as StatePartition.</summary>
internal sealed class SeparateLandBudget
{
    private readonly Campaign _campaign;
    private readonly ProvinceTopology _map;
    private readonly long[] _areas;
    private readonly Dictionary<int, Residents> _regions = new();
    internal SeparateLandSize Size { get; private set; }

    internal SeparateLandBudget(Campaign campaign)
    {
        _campaign = campaign;
        _map = campaign.ProvinceMap;
        _areas = SeparateLandArea.For(_map);
    }

    internal static SeparateLandSize Measure(Campaign campaign, PeaceDemand rounded) =>
        Read(campaign, rounded).Shown;

    internal static SeparateLandExchange Read(Campaign campaign, PeaceDemand rounded)
    {
        if (campaign?.ProvinceMap is null || rounded is not { IsSeparate: true }) return default;
        return new(MeasureSide(campaign, rounded.Provinces), MeasureSide(campaign, rounded.OfferProvinces));
    }

    private static SeparateLandSize MeasureSide(Campaign campaign, HashSet<int> requested)
    {
        if (requested.Count == 0) return default;
        var budget = new SeparateLandBudget(campaign);
        foreach (var province in requested)
            if (budget.IsLand(province)) budget.Add(province);
        return budget.Size;
    }

    internal bool IsLand(int province) =>
        province > 0 && province <= _map.ProvinceCount && !_map.IsWater(province) &&
        !_campaign.DestroyedProvinces.Contains(province);

    // Every parcel is from one region. A failed trial restores its running population totals.
    internal bool TryAdd(int[] parcel)
    {
        var prior = Size;
        int state = _map.ProvinceToState[parcel[0]];
        var residents = Region(state);
        var saved = residents.Selected;
        foreach (int p in parcel) Add(p);
        if (!Size.Over) return true;
        Size = prior;
        residents.Selected = saved;
        return false;
    }

    private Residents Region(int state)
    {
        if (!_regions.TryGetValue(state, out var residents))
        {
            residents = new Residents(_campaign.StateByMapIndex(state), _map);
            _regions.Add(state, residents);
        }
        return residents;
    }

    private void Add(int province)
    {
        var region = Region(_map.ProvinceToState[province]);
        long before = region.Population;
        region.Selected = region.With(region.Selected, province);
        Size = Size.Add(new(_areas[province], region.Population - before));
    }

    private readonly record struct Shares(int Count, long Cells, long Towns);

    private sealed class Residents
    {
        private readonly ScenarioState _state;
        private readonly Tuple<int[], long[]> _weights;
        private readonly Shares _all;
        internal Shares Selected;

        internal Residents(ScenarioState state, ProvinceTopology map)
        {
            _state = state;
            _weights = StatePartition.PopulationWeights(map);
            foreach (int p in map.ProvincesOfState(state?.MapIndex ?? -1)) _all = With(_all, p);
        }

        internal Shares With(Shares previous, int p) => new(previous.Count + 1,
            previous.Cells + _weights.Item1[p], previous.Towns + _weights.Item2[p]);

        internal long Population
        {
            get
            {
                if (_state is null || _state.Population <= 0 || Selected.Count == 0) return 0;
                if (Selected.Count == _all.Count) return _state.Population;
                double rural = _all.Cells > 0 ? Selected.Cells / (double)_all.Cells : Selected.Count / (double)_all.Count;
                float share = _all.Towns > 0
                    ? StatePartition.UrbanShare(_state, rural, Selected.Towns / (double)_all.Towns)
                    : (float)rural;
                return Math.Min(_state.Population, (long)MathF.Round(_state.Population * share));
            }
        }
    }
}
