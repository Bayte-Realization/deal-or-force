// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private void ClearNavigatorPage()
    {
        foreach (var child in _navigatorRows.GetChildren())
        {
            _navigatorRows.RemoveChild(child);
            child.QueueFree();
        }
        _navigatorButtons.Clear();
        _navigatorIndex = 0;
    }

    private int NavigatorTotal => _navigatorMatches.Count + _navigatorRegions.Count;

    private void DrawNavigator(int page)
    {
        ClearNavigatorPage();
        _navigatorPage = page;
        var first = page * NavigatorPageSize;
        var end = Math.Min(NavigatorTotal, first + NavigatorPageSize);
        _navigatorCount.Text = NavigatorTotal > NavigatorPageSize
            ? $"{first + 1}–{end} / {NavigatorTotal}" : NavigatorTotal.ToString(Loc.Culture);
        _navigatorPrevious.Visible = _navigatorNext.Visible = NavigatorTotal > NavigatorPageSize;
        _navigatorPrevious.Disabled = first == 0;
        _navigatorNext.Disabled = end == NavigatorTotal;
        var group = "";
        for (int i = first; i < end; i++)
        {
            var entry = NavigatorAt(i);
            if (entry.Group != group)
            {
                group = entry.Group;
                SectionRule(_navigatorRows, group);
            }
            AddNavigatorRow(entry);
        }
        if (NavigatorTotal == 0) _navigatorRows.AddChild(Title("No matches", 13, Ui.Colour("text.caption")));
        _navigatorScroll.ScrollVertical = 0;
        HighlightNavigator(0);
    }

    private NavigatorEntry NavigatorAt(int index)
    {
        int start = _navigatorRegionsFirst ? 0 : _navigatorMatches.Count;
        if (index < start) return _navigatorMatches[index];
        if (index >= start + _navigatorRegions.Count) return _navigatorMatches[index - _navigatorRegions.Count];
        var hit = _navigatorRegions[index - start];
        var owner = string.IsNullOrEmpty(hit.Tag) ? Tr("Unclaimed") : $"{hit.Tag} · {hit.Owner}";
        var detail = string.IsNullOrEmpty(hit.Alias) ? owner : $"{owner} · {hit.Alias}";
        return new NavigatorEntry(Tr("navigator.region.group"), hit.Name, detail,
            () => FocusRegionOnMap(hit.MapIndex), Region: hit.MapIndex);
    }

    private void AddNavigatorRow(NavigatorEntry entry)
    {
        bool region = entry.Region > 0;
        string key = region ? $"Nav_Region_{entry.Region}" : "Nav_" + entry.Name.Replace(' ', '_');
        var (row, _, meta, action) = ActionRow(key, entry.Name, entry.Purpose,
            () => Choose(entry), region ? "navigator.region.focus" : Tr("Open"));
        if (region)
        {
            meta.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            meta.ClipText = false;
            if (row.FindChild(key + "_Title", true, false) is Label title)
            {
                title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                title.ClipText = false;
                title.Text = entry.Name;
            }
            action.AccessibilityName = $"{entry.Name} · {entry.Purpose}";
        }
        if (Platform.PlatformProfile.Current.IsTouchPrimary)
            action.CustomMinimumSize = new Vector2(action.CustomMinimumSize.X, NavigatorTouchHeight);
        _navigatorRows.AddChild(row);
        _navigatorButtons.Add(action);
    }

    private void TurnNavigatorPage(int step)
    {
        var page = _navigatorPage + step;
        if (page < 0 || page * NavigatorPageSize >= NavigatorTotal) return;
        DrawNavigator(page);
        Ui.FocusInputIfDesktop(_navigatorSearch);
    }

    /// <summary>Which row the keyboard is on. A dimmer modulate, because the arrow keys are not
    /// focus and a navigator that steals the focus ring from the search field would stop the
    /// player from typing.</summary>
    private void HighlightNavigator(int index)
    {
        if (_navigatorButtons.Count == 0) return;
        _navigatorIndex = Math.Clamp(index, 0, _navigatorButtons.Count - 1);
        for (var i = 0; i < _navigatorButtons.Count; i++)
            _navigatorButtons[i].Modulate = i == _navigatorIndex ? Colors.White : new Color(.78f, .78f, .78f);
    }

    private void MoveNavigator(int step)
    {
        if (_navigatorButtons.Count == 0) return;
        int target = _navigatorPage * NavigatorPageSize + _navigatorIndex + step;
        if (target < 0 || target >= NavigatorTotal) return;
        int page = target / NavigatorPageSize;
        if (page != _navigatorPage)
        {
            DrawNavigator(page);
            Callable.From(RevealNavigatorSelection).CallDeferred();
        }
        HighlightNavigator(target % NavigatorPageSize);
        RevealNavigatorSelection();
    }

    private void RevealNavigatorSelection()
    {
        if (_navigatorLayer.Visible && _navigatorButtons.Count > 0)
            _navigatorScroll.EnsureControlVisible(_navigatorButtons[_navigatorIndex]);
    }

    private void ActivateNavigator()
    {
        if (_navigatorButtons.Count == 0) return;
        _navigatorButtons[Math.Clamp(_navigatorIndex, 0, _navigatorButtons.Count - 1)]
            .EmitSignal(Button.SignalName.Pressed);
    }
}
