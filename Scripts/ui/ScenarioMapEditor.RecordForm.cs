// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ScenarioMapEditor
{
    private sealed class RecordForm
    {
        private readonly Label _title = Caption(""), _tip = Caption("");
        private readonly CodeEdit _code = new() { Name = "RecordJson", SizeFlagsVertical = SizeFlags.ExpandFill,
            WrapMode = TextEdit.LineWrappingMode.Boundary, GuttersDrawLineNumbers = true };
        private readonly ScrollContainer _scroll = new() { Name = "RecordFields",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = SizeFlags.ExpandFill };
        private readonly VBoxContainer _fields = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        private readonly Dictionary<ScenarioRecordField, (LineEdit Input, string Initial)> _inputs = new();
        private string _initialJson, _message;
        private Button _switch;
        private Action _changed;
        internal int Current { get; private set; }
        internal ScenarioMapDraft.StoredRow Source { get; private set; }

        internal bool Dirty => Source is not null && (_code.Visible ? _code.Text != _initialJson :
            _inputs.Values.Any(pair => pair.Initial != pair.Input.Text));

        internal void Build(Container split, Action changed)
        {
            _changed = changed;
            var panel = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            split.AddChild(panel);
            var heading = new HBoxContainer { CustomMinimumSize = new Vector2(0, 44) };
            panel.AddChild(heading);
            _title.Name = "RecordTitle";
            _title.VerticalAlignment = VerticalAlignment.Center;
            _title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _title.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
            heading.AddChild(_title);
            _switch = ActionButton("RecordMode", "JSON", () => Switch(!_code.Visible));
            heading.AddChild(_switch);
            panel.AddChild(_tip);
            panel.AddChild(_scroll);
            _scroll.AddChild(_fields);
            panel.AddChild(_code);
            _code.TextChanged += Change;
        }

        internal void Show(int current, ScenarioMapDraft.StoredRow source, string caption, bool neutral)
        {
            Source = source;
            Current = current;
            foreach (var child in _fields.GetChildren()) { _fields.RemoveChild(child); child.QueueFree(); }
            _inputs.Clear();
            _code.Text = _initialJson = "";
            _title.Text = source is null ? Loc.Get("scenario.record.none") : caption;
            _switch.Visible = source is not null;
            _message = source is null ? "" : Help(source, neutral);
            Switch(false);
            if (source is null) return;
            var data = ScenarioJsonFields.Object(source.Json);
            foreach (var field in source.Table.Fields)
            {
                if (data[field.Key] is not JsonValue value) continue;
                if (field.Key == "LimitedUntilDay" && data["Limited"]?.GetValue<bool>() != true) continue;
                AddField(field, value);
            }
            _scroll.ScrollVertical = 0;
        }

        private static string Help(ScenarioMapDraft.StoredRow source, bool neutral)
        {
            if (neutral && source.Table.Key is "Wars" or "Organizations" or "Sponsorships" or "TradeRoutes" or
                "LandArrangements" or "DealOffers" or "UltimatumPapers") return Loc.Get("scenario.record.neutral");
            return source.Table.Key == "TradeRoutes" ? Loc.Get("scenario.record.volatile") :
                Loc.Format("scenario.record.day", source.Day);
        }

        private void Switch(bool json)
        {
            _scroll.Visible = !json;
            _code.Visible = json;
            _tip.Text = json ? Loc.Get("scenario.record.json") : _message;
            _switch.Text = json ? Loc.Get("scenario.record.fields") : "JSON";
            if (json)
            {
                _code.Text = Source.Json;
                _initialJson = _code.Text;
                _code.ClearUndoHistory();
            }
            Change();
        }

        private void Change()
        {
            _switch.Disabled = Dirty;
            _changed();
        }

        private void AddField(ScenarioRecordField field, JsonValue value)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 12);
            _fields.AddChild(row);
            var percent = field.Kind == ScenarioRecordField.Format.Fraction;
            var title = Caption(field.Title + (percent ? " (%)" : ""));
            title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            title.VerticalAlignment = VerticalAlignment.Center;
            row.AddChild(title);
            var text = percent ? (value.GetValue<double>() * 100).ToString("0.####", Loc.Culture) : value.ToString();
            var edit = new LineEdit
            {
                Name = "Record_" + field.Key, Text = text, CustomMinimumSize = new Vector2(146, 44),
                SizeFlagsHorizontal = SizeFlags.ExpandFill, SelectAllOnFocus = true,
                Alignment = field.Kind == ScenarioRecordField.Format.Text ? HorizontalAlignment.Left : HorizontalAlignment.Right
            };
            edit.AddThemeFontOverride("font", PresentationFonts.Tabular());
            row.AddChild(edit);
            _inputs.Add(field, (edit, text));
            edit.TextChanged += _ => Change();
        }

        internal string Read()
        {
            if (_code.Visible) return _code.Text;
            var next = ScenarioJsonFields.Object(Source.Json);
            foreach (var (field, entry) in _inputs)
            {
                if (entry.Initial == entry.Input.Text) continue;
                next[field.Key] = ConvertValue(field, entry.Input.Text.Trim());
            }
            return next.ToJsonString();
        }

        private static JsonNode ConvertValue(ScenarioRecordField field, string input)
        {
            if (field.Kind == ScenarioRecordField.Format.Text) return JsonValue.Create(input);
            if (field.Kind == ScenarioRecordField.Format.Count)
            {
                if (int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return JsonValue.Create(n);
            }
            else if (double.TryParse(input.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value))
            {
                if (field.Kind == ScenarioRecordField.Format.Fraction)
                {
                    if (value is < 0 or > 100)
                        throw new InvalidDataException(Loc.Format("scenario.record.range", field.Title, 0, 100));
                    value /= 100;
                }
                return JsonValue.Create(value);
            }
            throw new InvalidDataException(Loc.Format("scenario.record.number", field.Title));
        }
    }
}
