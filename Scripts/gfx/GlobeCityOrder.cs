// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public sealed partial class GlobePresentation
{
    // One ownership revision can occur in several worlds. The token carries
    // reference identity without keeping an old province grid alive.
    private readonly record struct CityOrderKey(
        object Map, int TreeVersion, int Count, int Limit, int Capitals, int Ownership, int Player, int Selected);

    private readonly record struct CityWindow(
        float South, float North, float West, float East, bool AllLongitudes, Vector3I Bucket)
    {
        public bool CoversWorld(int count) => AllLongitudes && North - South >= 150f && count <= 600;
    }

    private CityOrderKey _globalOrderKey;
    private List<int> _globalCityOrder;
    private (CityOrderKey Order, Vector3I Bucket, bool Flat) _atlasViewKey;
    private readonly List<(int Rank, int City)> _rankedCities = new();

    private CityWindow VisibleCities(in CityPassContext pass)
    {
        ComputeGeoFrustumBounds(pass.Viewport, pass.RootBasis, 4f, out var south, out var north,
            out var west, out var east, out var full, out var lat, out var lon, out var span);
        return new(south, north, west, east, full, new(lat, lon, span));
    }

    private void QueryCities(CityWindow view) => SearchGeoRTree(_cityRTree, _cityQueryScratch,
        view.South, view.North, view.West, view.East, view.AllLongitudes);

    private void PlaceClassicCities(ref CityPassContext pass, int leading, CityWindow view)
    {
        foreach (var index in _cityCapitals)
        {
            if (pass.Used >= pass.Limit) break;
            _cityDone.Add(index);
            if (PlaceCity(index, ref pass, out var box)) _capitalNameBoxes.Add(box);
        }
        var key = (_flatMap, view.Bucket, pass.Candidates, _cityRTreeVersion, _cities.Count, _capitalRevision);
        if (key != _cityClassicBucketKey)
        {
            RebuildClassicOrder(view, pass.Candidates);
            _cityClassicBucketKey = key;
        }
        foreach (int index in _cityFrustumClassicOrder)
        {
            if (pass.Used >= pass.Limit) break;
            if (index >= leading && !pass.StarsNamed) NameStars(ref pass);
            if (pass.Used >= pass.Limit) break;
            if (!_cityDone.Contains(index)) PlaceCity(index, ref pass, out _);
        }
        if (!pass.StarsNamed) NameStars(ref pass);
    }

    private void RebuildClassicOrder(CityWindow view, int candidates)
    {
        _cityFrustumClassicOrder.Clear();
        if (_cityRTree is null || view.CoversWorld(candidates))
        {
            for (int i = 0; i < candidates; i++)
                if (!IsCapitalNow(i)) _cityFrustumClassicOrder.Add(i);
            return;
        }
        QueryCities(view);
        foreach (int i in _cityQueryScratch)
            if (i < candidates && !IsCapitalNow(i)) _cityFrustumClassicOrder.Add(i);
        _cityFrustumClassicOrder.Sort();
    }

    private int CityOwner(int index, ushort[] owners)
    {
        if (owners is null || (uint)index >= (uint)_cityAnchors.Length) return 0;
        var id = _cityAnchors[index].ProvinceId;
        return id > 0 && id < owners.Length ? owners[id] : 0;
    }

    private readonly record struct CityFocus(CityOrderKey Order, int Home, int Selected)
    {
        public bool Favours(int owner) => owner > 0 && (owner == Order.Player || owner == Order.Selected);
    }

    private CityFocus FindSeats(CityOrderKey key, ushort[] owners)
    {
        int home = -1, selected = -1;
        foreach (var i in _cityCapitals)
        {
            var owner = CityOwner(i, owners);
            if (owner == 0) continue;
            if (home < 0 && owner == key.Player) home = i;
            if (selected < 0 && owner == key.Selected) selected = i;
        }
        return new(key, home, selected);
    }

    private List<int> GlobalCityOrder(CityOrderKey key, ushort[] owners)
    {
        if (_globalCityOrder is not null && _globalOrderKey == key) return _globalCityOrder;
        _globalCityOrder = BuildGlobalOrder(FindSeats(key, owners), owners);
        _globalOrderKey = key;
        return _globalCityOrder;
    }

    private List<int> BuildGlobalOrder(CityFocus focus, ushort[] owners) =>
        MapLabelPriority.OrderCityCandidates(_cityCapitals, focus.Home, focus.Selected, focus.Order.Limit,
            i => focus.Favours(CityOwner(i, owners)));

    private void RankVisibleCities(CityWindow view, CityOrderKey key, ushort[] owners)
    {
        var current = (key, view.Bucket, _flatMap);
        if (current == _atlasViewKey) return;
        QueryCities(view);
        var focus = FindSeats(key, owners);
        _rankedCities.Clear();
        // Compute each rank once. The second sort key is the authored
        // catalogue position, so equal ranks keep a deterministic order.
        foreach (int i in _cityQueryScratch)
        {
            bool capital = IsCapitalNow(i);
            if (!capital && i >= key.Limit) continue;
            int rank = i == focus.Home ? 0 : i == focus.Selected ? 1 :
                capital ? 2 : focus.Favours(CityOwner(i, owners)) ? 3 : 4;
            _rankedCities.Add((rank, i));
        }
        _rankedCities.Sort();
        _atlasViewKey = current;
    }

    private void PlaceOrderedAtlasCities(ref CityPassContext pass, int leading, CityWindow view,
        CampaignRenderSnapshot snap, bool allowCampaignRead)
    {
        ResolveCitySnapshotContext(snap, allowCampaignRead, out var player, out var owners, out var revision);
        var map = _provinceTopology ?? (allowCampaignRead ? _campaign?.ProvinceMap : null);
        var key = new CityOrderKey(map?.CacheIdentity, _cityRTreeVersion, _cities.Count, pass.Candidates,
            _capitalRevision, revision, player, _highlightedNation);
        var world = _cityRTree is null || view.CoversWorld(pass.Candidates);
        if (!world) RankVisibleCities(view, key, owners);
        var ordered = world ? GlobalCityOrder(key, owners) : null;
        int count = ordered?.Count ?? _rankedCities.Count;
        var placedOrdinary = 0;
        for (var i = 0; i < count && pass.Used < pass.Limit; i++)
        {
            var index = world ? ordered[i] : _rankedCities[i].City;
            var capital = IsCapitalNow(index);
            if (!capital && placedOrdinary >= leading && !pass.StarsNamed) NameStars(ref pass);
            if (pass.Used >= pass.Limit) break;
            if (!_cityDone.Add(index)) continue;
            if (PlaceCity(index, ref pass, out var room) && capital) _capitalNameBoxes.Add(room);
            if (!capital) placedOrdinary++;
        }
        if (!pass.StarsNamed) NameStars(ref pass);
        PlaceRivers(ref pass);
        EmitFadeOutPins(ref pass);
    }
}
