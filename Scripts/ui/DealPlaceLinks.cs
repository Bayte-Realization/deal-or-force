// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Deal regions can split, reunite and reuse their numbers. Only navigate to recorded land.</summary>
internal static class DealPlaceLinks
{
    internal readonly record struct Place(int Province, string Name, string Route);

    internal static int[] CurrentRegions(Campaign world, IReadOnlyList<int> provinces)
    {
        var regions = new List<int>();
        foreach (var point in Points(world, provinces)) regions.Add(point.Region.MapIndex);
        return regions.ToArray();
    }

    private static IEnumerable<(ScenarioState Region, int Province)> Points(Campaign world, IReadOnlyList<int> provinces)
    {
        if (world?.ProvinceMap is not { } map || provinces is null) yield break;
        var seen = new HashSet<int>();
        foreach (var p in provinces)
        {
            if (!IsLand(map, p)) continue;
            var id = map.ProvinceToState[p];
            if (seen.Add(id) && world.StateByMapIndex(id) is { } region) yield return (region, p);
        }
    }

    internal static bool IsLand(ProvinceTopology map, int p) =>
        map is not null && p > 0 && p <= map.ProvinceCount && !map.IsWater(p);

    private static IEnumerable<Place> Places(Campaign c, DealLocation location)
    {
        var giver = c.NationById(location.GiverId);
        var receiver = c.NationById(location.ReceiverId);
        var route = giver is null || receiver is null ? "" : $"{giver.DisplayName} → {receiver.DisplayName}";
        foreach (var (region, province) in Points(c, location.Provinces))
            yield return new(province, RegionNames.DisplayName(c, region), route);
    }

    internal static void Add(VBoxContainer parent, Campaign c, DealLocation location, Action<int> focus)
    {
        foreach (var place in Places(c, location))
            parent.AddChild(Link(place, focus));
    }

    // The clipping also ticks between live HUD reads. Copy names and anchors while the
    // map and chronicle agree, then let the simulation continue before building controls.
    private static List<Place> ReadPlaces(Campaign c, NewsFeed.Line line)
    {
        var items = new List<Place>();
        if (c is null || !DealLocations.IsDeal(line?.Kind)) return items;
        var acquire = !c.AccessGate.IsHeldByCurrentThread;
        if (acquire && !c.TryEnterRead(0, requestWindowOnMiss: false)) return null;
        try
        {
            foreach (var location in DealLocations.For(c, line)) items.AddRange(Places(c, location));
            return items;
        }
        finally { if (acquire) c.ExitRead(); }
    }

    internal static bool AddArchive(VBoxContainer parent, Campaign c, NewsFeed.Line line, Action<int> focus)
    {
        var items = ReadPlaces(c, line);
        if (items is null) return false;
        foreach (var place in items) parent.AddChild(Link(place, focus));
        return true;
    }

    // One stable-height row below the dispatch, also in the classic headline stack.
    // A missed read (null) is retried by the next clipping tick, just like DispatchText.
    internal static bool? Fill(VBoxContainer holder, Campaign c, NewsFeed.Line line, Action<int> focus)
    {
        foreach (var child in holder.GetChildren())
        {
            holder.RemoveChild(child);
            child.QueueFree();
        }
        var items = ReadPlaces(c, line);
        holder.Visible = items is { Count: > 0 };
        if (items is null) return null;
        if (!holder.Visible) return false;
        holder.AddChild(items.Count == 1 ? Link(items[0], focus) : Browser(items, focus));
        return true;
    }

    private static HBoxContainer Browser(List<Place> items, Action<int> focus)
    {
        var row = new HBoxContainer { Name = "DealPlaceBrowser" };
        var current = 0;
        var next = MakeButton(">", "DealPlaceNext", "deal.places.next");
        var back = MakeButton("<", "DealPlacePrevious", "deal.places.previous");
        var main = Link(items[0], _ => focus(items[current].Province));
        row.AddChild(back);
        row.AddChild(main);
        row.AddChild(next);
        back.Pressed += () => Turn(-1);
        next.Pressed += () => Turn(1);
        Turn(0);
        return row;

        void Turn(int step)
        {
            current = (current + step + items.Count) % items.Count;
            Update(main, items[current], $"{current + 1}/{items.Count}  ");
        }
    }

    private static Button Link(Place place, Action<int> focus)
    {
        var button = MakeButton("", "DealPlace", "deal.places.show");
        button.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        button.ClipText = true;
        button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        button.Pressed += () => focus(place.Province);
        Update(button, place, "");
        return button;
    }

    private static void Update(Button button, Place place, string prefix)
    {
        button.Name = "DealPlace_" + place.Province;
        button.Text = prefix + Loc.Format("deal.places.show", place.Name);
        button.AccessibilityName = button.TooltipText = (button.Text + "\n" + place.Route).TrimEnd();
    }

    private static Button MakeButton(string text, string name, string key)
    {
        var button = new Button
        {
            Name = name, Text = text, CustomMinimumSize = new Vector2(44, 44),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        if (text.Length > 0) button.AccessibilityName = button.TooltipText = Loc.Get(key);
        MenuChromeTheme.StyleWellButton(button, fontSize: 13);
        return button;
    }
}
