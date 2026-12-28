// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;
using Godot;
using DraftWorld = DealOrForce.Simulation.ScenarioMapDraft;

namespace DealOrForce;

public partial class ScenarioMapEditor
{
    private sealed class SnapshotMissionSheet(DraftWorld.SavedMissions saved)
    {
        private readonly MissionSide _first = new(saved.First, saved.Today, "1");
        private readonly MissionSide _second = new(saved.Second, saved.Today, "2");

        internal void Build(TabContainer tabs, string first, string second, int width)
        {
            var scroll = new ScrollContainer { Name = "SnapshotMissions", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            tabs.AddChild(scroll);
            void ShowCount()
            {
                var count = (_first.Active ? 1 : 0) + (_second.Active ? 1 : 0);
                tabs.SetTabTitle(3, PairLabel("missions") + (count == 0 ? "" : $" · {count}"));
            }
            var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            scroll.AddChild(body);
            body.AddChild(Caption(Loc.Format("scenario.pair.mission_help", saved.Today)));
            var sides = new BoxContainer { Vertical = width < 664 };
            sides.AddThemeConstantOverride("separation", 14);
            body.AddChild(sides);
            _first.Build(sides, first, second, ShowCount);
            _second.Build(sides, second, first, ShowCount);
            ShowCount();
        }

        internal DraftWorld.MissionEdits Changes()
        {
            var a = _first.Read();
            var b = _second.Read();
            return a is null && b is null ? null : new(a, b);
        }

        private sealed class MissionSide(DiplomaticMission original, int today, string suffix)
        {
            private readonly CheckBox _enabled = new() { Name = "SnapshotMissionActive" + suffix,
                ButtonPressed = original is not null, CustomMinimumSize = new Vector2(0, 44) };
            private readonly Dictionary<string, (LineEdit Field, string Saved)> _fields = new();
            internal bool Active => _enabled.ButtonPressed;

            internal void Build(Container sides, string from, string to, Action changed)
            {
                var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                sides.AddChild(box);
                _enabled.Text = $"{from}  →  {to}";
                box.AddChild(_enabled);
                var state = Caption("");
                box.AddChild(state);
                var fields = new GridContainer { Columns = 2 };
                fields.AddThemeConstantOverride("h_separation", 8);
                box.AddChild(fields);
                Number(fields, "days", original is null ? null : original.EndsDay - today);
                Number(fields, "political", original?.WeeklyPoliticalCost);
                Number(fields, "cash", original?.WeeklyCash);
                Number(fields, "goodwill", original?.WeeklyOpinion);
                Number(fields, "cap", original?.OpinionCap);
                var schedule = Caption("");
                schedule.Name = "SnapshotMissionPayment" + suffix;
                box.AddChild(schedule);
                void Show(bool on)
                {
                    fields.Visible = schedule.Visible = on;
                    state.Text = on ? History() : PairLabel(original is null ? "mission_absent" : "mission_recall");
                    schedule.Text = Payment();
                }
                _fields["days"].Field.TextChanged += _ => schedule.Text = Payment();
                _enabled.Toggled += on => { Show(on); changed(); };
                Show(_enabled.ButtonPressed);
            }

            private string History() => original is null ? PairLabel("mission_new") :
                Loc.Format("scenario.pair.mission_history", original.StartedDay, original.PaidWeeks, original.LastPaidDay);

            private string Payment()
            {
                var next = Math.Max(1L, (long)(original?.LastPaidDay ?? today) + 7 - today);
                if (int.TryParse(_fields["days"].Field.Text, out var remaining) && remaining <= next)
                    return PairLabel("mission_no_payment");
                return Loc.Format("scenario.pair.mission_next", today + next);
            }

            private void Number(Container grid, string key, float? value)
            {
                var text = value?.ToString("G", Loc.Culture) ?? "";
                grid.AddChild(FieldCaption(PairLabel("mission_" + key)));
                var field = new LineEdit
                {
                    Name = "SnapshotMission_" + key + suffix, Text = text, PlaceholderText = PairLabel("mission_default"),
                    SelectAllOnFocus = true, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(98, 44),
                    VirtualKeyboardType = key == "days" ? LineEdit.VirtualKeyboardTypeEnum.Number :
                        LineEdit.VirtualKeyboardTypeEnum.NumberDecimal
                };
                grid.AddChild(field);
                _fields.Add(key, (field, text));
            }

            private float? Changed(string key)
            {
                var (field, saved) = _fields[key];
                var text = field.Text.Trim();
                if (saved == text) return null;
                if (float.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
                    float.IsFinite(n) && n >= 0) return n;
                throw ScenarioSnapshotTerms.Invalid("scenario.pair.mission_" + key);
            }

            internal DraftWorld.MissionEdit Read()
            {
                if (!_enabled.ButtonPressed) return original is null ? null : new(false);
                var days = Changed("days");
                if (days is float n && (n != MathF.Truncate(n) || n is < 1 or > 730))
                    throw ScenarioSnapshotTerms.Invalid("scenario.pair.mission_days");
                var edit = new DraftWorld.MissionEdit(true, (int?)days, Changed("political"), Changed("cash"),
                    Changed("goodwill"), Changed("cap"));
                return original is not null && edit == new DraftWorld.MissionEdit(true) ? null : edit;
            }
        }
    }
}
