using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    internal sealed record BrowserOptions(bool MapReady, bool Compact, string Workspace,
        Func<ScenarioEntry, string> Facts = null);

    // One instance per open view. Both menus browse manifests and thumbnails
    // without creating a campaign. The previous instance owns no global UI.
    internal sealed partial class ScenarioBrowser(VBoxContainer rows, BrowserOptions options,
        Action<string> remember, Action<ScenarioAction, ScenarioEntry, Label> open)
    {
        private readonly bool phone = Platform.PlatformProfile.Current?.IsTouchPrimary == true || OS.HasFeature("mobile");
        private bool compact => options.Compact;
        private readonly Dictionary<ScenarioEntry, (Button Card, TextureRect Image)> _items = new();
        private ScenarioEntry _chosen;
        private ScrollContainer _scroll;
        private VBoxContainer _cards;
        private Label _error;
        private Button _play, _history, _borders, _edit;

        internal void Show(IReadOnlyList<ScenarioEntry> entries, string preferred)
        {
            var columns = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
            columns.AddThemeConstantOverride("separation", 18);
            rows.AddChild(columns);
            _scroll = new ScrollContainer { Name = "ScenarioList", SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsStretchRatio = .8f, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            // Reserve eleven em beside the thumbnail, insets and scrollbar. A
            // neutral opening then fits two whole lines at the largest text size.
            if (phone) _scroll.CustomMinimumSize = new Vector2(96 + 11 * Ui.Text(16), 0);
            columns.AddChild(_scroll);
            _cards = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _cards.AddThemeConstantOverride("separation", phone ? 4 : 10);
            _scroll.AddChild(_cards);
            var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.65f };
            details.AddThemeConstantOverride("separation", compact ? 6 : 12);
            columns.AddChild(details);
            CreatePreview(details);
            CreateToolbar(details);
            foreach (var entry in entries) AddCard(entry);
            Choose(entries.FirstOrDefault(e => e.Id == preferred) ?? entries.FirstOrDefault());
            Workshop();
            FillPictures(entries);
        }

        private void CreateToolbar(VBoxContainer details)
        {
            _error = Title("", 14, Ui.Colour("state.warning"));
            _error.Visible = false;
            _error.Name = "ScenarioOpenError";
            _error.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            details.AddChild(_error);
            var launch = new HBoxContainer();
            launch.AddThemeConstantOverride("separation", 10);
            details.AddChild(launch);
            Button Add(string key, string name, Action run, bool primary = false)
            {
                var height = phone ? 46 : primary && !compact ? 50 : 44;
                var button = ScenarioButton(key, run, height, primary);
                button.Name = name;
                if (phone) WrapTouchCaption(button);
                launch.AddChild(button);
                return button;
            }
            _play = Add("Choose country on map", "StartSelectedScenario", Play, true);
            _play.SizeFlagsStretchRatio = phone ? 1.15f : 1.26f;
            _borders = Add("scenario.border.tab", "EditScenarioBorders", () => Edit(ScenarioAction.SourceBorders));
            _borders.TooltipText = Loc.Get("scenario.border.shortcut");
            _history = Add("scenario.sheet.editor", "EditScenarioHistory", () => Edit(ScenarioAction.SourceHistory));
            _history.TooltipText = Loc.Get("scenario.border.history");
            _edit = Add("Edit selected scenario on map", "EditSelectedScenario", () => Edit(ScenarioAction.EditFile));
            // Give touch commands equal room for whole words at large text sizes.
            if (phone) return;
            _borders.SizeFlagsStretchRatio = .72f;
            _history.SizeFlagsStretchRatio = 1.1f;
            _edit.SizeFlagsStretchRatio = .92f;
        }

        private void Edit(ScenarioAction action)
        {
            if (_chosen is not null) open(action, _chosen, _error);
        }

        private void Play() => Edit(ScenarioAction.Play);

        private static void WrapTouchCaption(Button button)
        {
            button.ClipText = false;
            button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }

        private void AddCard(ScenarioEntry entry)
        {
            var card = ScenarioButton("", () => Choose(entry), phone ? 58 : compact ? 128 : 190);
            card.ToggleMode = true;
            card.SetMeta("scenario_id", entry.Id);
            card.TooltipText = Loc.Get("Click to choose this scenario, double-click to start it.");
            _cards.AddChild(card);
            _items.Add(entry, (card, ScenarioThumbnail(card, entry, compact, phone)));
            card.GuiInput += input =>
            {
                if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left, DoubleClick: true })
                {
                    Choose(entry);
                    card.AcceptEvent();
                    Play();
                }
            };
        }

        private void Choose(ScenarioEntry entry)
        {
            var previous = _chosen;
            _chosen = entry;
            remember(entry?.Id ?? "");
            if (previous is not null && previous != entry) SelectCard(previous, false);
            if (entry is not null) SelectCard(entry, true);
            _error.Text = "";
            _error.Hide();
            UpdateToolbar();
            UpdateCaptions();
            ShowPlate(entry);
            ShowDate(entry);
        }

        private void SelectCard(ScenarioEntry entry, bool selected)
        {
            var card = _items[entry].Card;
            card.SetPressedNoSignal(selected);
            MenuChromeTheme.StyleWellButton(card, selected: selected, fontSize: 15);
            var name = card.FindChild("ScenarioCardTitle", true, false) as Label;
            name?.AddThemeColorOverride("font_color", Ui.Colour(selected ? "shell.brass_hi" : "shell.paper"));
            if (selected) Callable.From(() =>
            {
                if (entry == _chosen && Live && IsInstanceValid(card)) _scroll.EnsureControlVisible(card);
            }).CallDeferred();
        }

        private void UpdateToolbar()
        {
            var native = ScenarioHistoryDraft.CanOpen(_chosen, options.Workspace);
            _history.Visible = native;
            _borders.Visible = native && ScenarioHistoryDraft.OffersBorderMap(_chosen.Manifest);
            _play.Text = Loc.Get(native ? "scenario.source.choose" : "Choose country on map");
            _play.Disabled = _chosen is null;
            _edit.Visible = _chosen is not null;
            _edit.Text = Loc.Get(native ? "scenario.border.snapshot" : "Edit selected scenario on map");
            _edit.Disabled = !options.MapReady || !_edit.Visible;
            _edit.TooltipText = Loc.Get(native ? "scenario.border.snapshot_hint" :
                _edit.Disabled ? "Generated scenarios: use Edit current world on map to create a copy."
                : "Workspace scenarios save in place; base and mod scenarios become independent copies.");
        }

        private void UpdateCaptions()
        {
            _name.Text = _chosen is null ? "" : Loc.Get(_chosen.Name);
            _facts.Text = _chosen is null ? "" : ScenarioFactsLine(_chosen);
            _facts.Visible = _facts.Text.Length > 0;
            _description.Text = _chosen is null ? Loc.Get("Create / select mod") : Brief(_chosen);
            _text.ScrollVertical = 0;
        }

        private string Brief(ScenarioEntry entry)
        {
            var key = entry.Description;
            if (entry.Manifest is { } data &&
                key is "scenario.brief.2024" or "scenario.brief.2024_neutral" or "scenario.brief.1986" or "scenario.brief.1986_neutral")
                key = key.Replace("_neutral", "", StringComparison.Ordinal) + (data.NeutralStart ? "_neutral" : "");
            return Loc.Get(key) + (options.Facts is null ? "" : ScenarioMapLine(entry));
        }

        private string ScenarioFactsLine(ScenarioEntry entry)
        {
            var facts = options.Facts?.Invoke(entry);
            if (!string.IsNullOrEmpty(facts)) return facts;
            var data = entry.Manifest;
            if (data is null || !data.TryResolveStartDate(out var start, out _) || !Loc.Has("era." + data.Era)) return "";
            if (!HasLocalPlate(entry) || !File.Exists(ScenarioPlatePath(entry, "preview.jpg"))) return "";
            return new GameDate(start.Year, start.Month, start.Day).Display() + "  ·  " + Loc.Get("era." + data.Era);
        }

        private void Workshop()
        {
            rows.AddChild(MenuChromeTheme.CreateEngravedRule("WorkshopRule", 1f));
            var heading = Title("Workshop", compact ? 15 : 18, Ui.Colour("text.accent"));
            rows.AddChild(heading);
            var actions = new GridContainer { Name = "WorkshopActions", Columns = 3 };
            actions.AddThemeConstantOverride("h_separation", 8);
            actions.AddThemeConstantOverride("v_separation", 5);
            rows.AddChild(actions);
            void Add(string caption, ScenarioAction action, string nodeName)
            {
                var button = ScenarioButton(caption, () => open(action, _chosen, _error), phone ? 46 : compact ? 36 : 40);
                button.Name = nodeName;
                if (phone)
                {
                    // Let the grid grow just the row that needs a second line.
                    WrapTouchCaption(button);
                    button.AddThemeColorOverride("font_color", MenuChromeTheme.Paper);
                }
                if (action is ScenarioAction.Copy or ScenarioAction.Map) button.Disabled = !options.MapReady;
                actions.AddChild(button);
            }
            Add("studio.open_btn", ScenarioAction.Studio, "OpenModContentStudio");
            Add("Content editor", ScenarioAction.Content, "OpenContentEditor");
            Add("UI layout editor", ScenarioAction.Layout, "OpenLayoutEditor");
            Add("Country editor", ScenarioAction.Country, "OpenCountryEditor");
            Add("Flag editor", ScenarioAction.Flag, "OpenFlagEditor");
            Add("Event editor", ScenarioAction.Events, "OpenEventEditor");
            Add("World mechanics", ScenarioAction.Mechanics, "OpenWorldMechanics");
            Add("Create scenario from this world", ScenarioAction.Copy, "CopyScenario");
            Add("Edit current world on map", ScenarioAction.Map, "OpenMapEditor");
        }
    }
}
