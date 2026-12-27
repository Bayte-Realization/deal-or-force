// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Platform;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ScenarioMapEditor
{
    private void EditWorldRecords()
    {
        _map.FinishStroke();
        OpenRecords(this, "scenario.record.title", Draft.WorldRecords(), RefreshStatus);
    }

    internal static void OpenRecords(Control owner, string title, ScenarioRecordBook book, Action changed, string filter = "")
    {
        var (window, rows) = EditorDialog(owner, "WorldRecords", title, 1120, 682);
        new RecordPanel(book, window, changed).Build(rows, filter);
        window.PopupCentered();
    }

    private sealed class RecordPanel(ScenarioRecordBook book, Window window, Action saved)
    {
        private const int Page = 36;
        private ScenarioRecordTable Table => book.Tables[_type.Selected];
        private readonly OptionButton _type = new() { Name = "RecordType", FitToLongestItem = false };
        private readonly LineEdit _filter = new() { Name = "RecordSearch", ClearButtonEnabled = true };
        private readonly ScrollContainer _scroll = new() { Name = "RecordScroll", SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        private readonly List<Button> _choices = new();
        private readonly Label _count = Caption("");
        private readonly Label _status = Caption("");
        private readonly RecordForm _form = new();
        private ScenarioRecordLabel[] _rows, _matches;
        private int _offset;
        private Button _prev, _next, _apply, _reset, _close;
        private bool _refreshing;

        internal void Build(VBoxContainer rows, string filter)
        {
            var split = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
            split.AddThemeConstantOverride("separation", 20);
            rows.AddChild(split);
            var browser = new VBoxContainer { CustomMinimumSize = new Vector2(window.Size.X * .33f, 0) };
            split.AddChild(browser);
            _form.Build(split, Changed);
            BuildIndex(browser);
            Footer(rows);
            Reload(filter);
        }

        private void BuildIndex(VBoxContainer browser)
        {
            _type.CustomMinimumSize = _filter.CustomMinimumSize = new Vector2(0, 44);
            foreach (var table in book.Tables) _type.AddItem($"{table.Title}  ·  {book.Count(table)}");
            _type.Select(Math.Max(0, book.Tables.ToList().FindIndex(t => book.Count(t) > 0)));
            _filter.PlaceholderText = Loc.Get("scenario.record.filter");
            _type.ItemSelected += _ => Reload();
            _filter.TextChanged += _ => Filter();
            browser.AddChild(_type);
            browser.AddChild(_filter);
            browser.AddChild(_scroll);
            var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _scroll.AddChild(column);
            for (var i = 0; i < Page; ++i)
            {
                int slot = i;
                var choice = ActionButton("RecordChoice" + i, "", () => Pick(_offset + slot));
                choice.ClipText = false;
                choice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                choice.Alignment = HorizontalAlignment.Left;
                choice.ToggleMode = true;
                choice.CustomMinimumSize = new Vector2(0, PlatformProfile.Current.IsTouchPrimary ? 46 : 35);
                column.AddChild(choice);
                _choices.Add(choice);
            }
            var paging = new HBoxContainer();
            browser.AddChild(paging);
            _count.HorizontalAlignment = HorizontalAlignment.Center;
            _count.VerticalAlignment = VerticalAlignment.Center;
            _count.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            paging.AddChild(_prev = ActionButton("RecordPrev", "scenario.record.prev", () => ShowPage(_offset - Page)));
            paging.AddChild(_count);
            paging.AddChild(_next = ActionButton("RecordNext", "scenario.record.next", () => ShowPage(_offset + Page)));
        }

        private void Footer(VBoxContainer rows)
        {
            var actions = new HBoxContainer();
            rows.AddChild(actions);
            _status.Name = "RecordStatus";
            _status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
            actions.AddChild(_status);
            actions.AddChild(_close = ActionButton("CloseRecords", "Close", () => window.QueueFree()));
            actions.AddChild(_reset = ActionButton("RevertRecord", "scenario.record.reset", () => Pick(_form.Current)));
            actions.AddChild(_apply = ActionButton("ApplyRecord", "Apply to draft", Apply));
            DealOrForceGame.StyleButton(_apply, true);
        }

        private void Reload(string filter = "")
        {
            _rows = book.Rows(Table);
            _filter.Text = filter;
            Filter();
        }

        private void Filter(int keep = -1)
        {
            var text = _filter.Text.Trim();
            _matches = text.Length == 0 ? _rows :
                _rows.Where(r => r.Search.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
            int position = Array.FindIndex(_matches, r => r.Index == keep);
            ShowPage(Math.Max(0, position / Page * Page), position);
        }

        private void ShowPage(int first, int selected = -1)
        {
            _offset = Math.Clamp(first, 0, Math.Max(0, _matches.Length - 1));
            _scroll.ScrollVertical = 0;
            for (var i = 0; i < _choices.Count; ++i)
            {
                var choice = _choices[i];
                choice.Visible = i + _offset < _matches.Length;
                if (!choice.Visible) continue;
                choice.Text = choice.TooltipText = _matches[i + _offset].Title;
            }
            _count.Text = _matches.Length == 0 ? "0" : Loc.Format("scenario.record.count",
                _offset + 1, Math.Min(_offset + Page, _matches.Length), _matches.Length);
            Pick(selected < 0 ? _offset : selected);
        }

        private void Pick(int current)
        {
            _refreshing = true;
            var valid = current >= 0 && current < _matches.Length;
            var item = valid ? _matches[current] : default;
            var source = valid ? book.Read(Table, item.Index) : null;
            _form.Show(current, source, item.Title, book.NeutralStart);
            for (var i = 0; i < _choices.Count; i++) _choices[i].SetPressedNoSignal(i + _offset == current && valid);
            _refreshing = false;
            Changed();
        }

        private void Changed()
        {
            if (_refreshing) return;
            var pending = _form.Dirty;
            if (pending) window.SetMeta("draft_busy", true);
            else if (window.HasMeta("draft_busy")) window.RemoveMeta("draft_busy");
            _status.Text = pending ? Loc.Get("scenario.record.edited") : "";
            _close.Disabled = _type.Disabled = pending;
            _filter.Editable = !pending;
            _prev.Disabled = pending || _offset == 0;
            _next.Disabled = pending || _offset + Page >= _matches.Length;
            foreach (var choice in _choices) choice.Disabled = pending;
            _reset.Disabled = _apply.Disabled = !pending;
        }

        private void Apply()
        {
            try
            {
                var selected = _form.Source.Index;
                book.Update(_form.Source, _form.Read());
                saved();
                _rows = book.Rows(Table);
                Filter(selected);
                _status.Text = Loc.Get("scenario.record.applied");
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException or ArgumentException or
                InvalidOperationException or JsonException or OverflowException)
            {
                _status.Text = ex is InvalidDataException ? ex.Message : Loc.Get("scenario.record.invalid");
            }
        }
    }
}
