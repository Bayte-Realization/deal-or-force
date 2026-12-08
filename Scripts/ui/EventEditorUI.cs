using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // The file being edited, kept while the game runs: closing the window to try an event loses nothing.
    private EventFileDocument _eventDocument;
    private string _eventSelected = "";

    /// <summary>
    /// The event editor: the events of a file of the author's mod, each with its title, text and picture, when it can
    /// happen (conditions picked from the catalogue), and its answers with their consequences (effects picked the
    /// same way) and where each leads next. The chains of the file are drawn as a graph. "Try it in the game" puts
    /// the event in front of the player's country now. Until 2 December an event was a form of fixed fields in Mod
    /// Studio or JSON by hand, and could not lead to another.
    /// </summary>
    private void OpenEventEditor(Action back = null)
    {
        if (_networkConnected || _isLoading || _campaign is null) return;
        var rows = AuthorWindow("Event editor", back, back is null ? "Close" : "Back", () => OpenEventEditor(back), readable: true);
        rows.AddChild(Title("Events of your mod: pick when they happen and what each answer does from lists, link answers into chains, and try an event in the running game.", 14, Ui.Colour("text.muted")));
        _authorDirty = false;

        var ownFiles = EventFilesOf(AuthorRoot);
        if (_eventDocument is null)
        {
            if (ownFiles.Count > 0) _eventDocument = EventFileDocument.Open(ownFiles[0].Path, ownFiles[0].Relative, isTheModsOwn: true);
            else
            {
                _eventDocument = EventFileDocument.Create("my_events");
                _eventSelected = _eventDocument.AddEvent(Tr("New event"));
            }
        }
        var document = _eventDocument;
        if (!document.EventIds.Contains(_eventSelected)) _eventSelected = document.EventIds.FirstOrDefault() ?? "";

        // ---- the file ----
        var fileRow = new HFlowContainer();
        fileRow.AddThemeConstantOverride("h_separation", 8);
        rows.AddChild(fileRow);
        fileRow.AddChild(Title("File", 13, Ui.Colour("text.muted")));
        var files = new OptionButton { Name = "EventFiles", CustomMinimumSize = new Vector2(280, 32) };
        files.AddItem(document.RelativePath + (document.DiskText is null ? "  · " + Tr("not saved yet") : ""));
        files.SetItemMetadata(0, "");
        foreach (var (path, relative) in ownFiles.Where(f => f.Relative != document.RelativePath))
        {
            files.AddItem(relative);
            files.SetItemMetadata(files.ItemCount - 1, path);
        }
        files.AddItem(Tr("New file…"));
        files.SetItemMetadata(files.ItemCount - 1, "new");
        files.ItemSelected += index =>
        {
            var chosen = files.GetItemMetadata((int)index).AsString();
            if (chosen.Length == 0) return;
            if (chosen == "new") { AskEventFileName(back); return; }
            _eventDocument = EventFileDocument.Open(chosen, ownFiles.First(f => f.Path == chosen).Relative, isTheModsOwn: true);
            _eventSelected = "";
            OpenEventEditor(back);
        };
        fileRow.AddChild(files);
        var copy = new OptionButton { Name = "EventCopyFrom", CustomMinimumSize = new Vector2(280, 32) };
        copy.AddItem(Tr("Copy a file of the game or a mod…"));
        foreach (var (path, label) in EventSources())
        {
            copy.AddItem(label);
            copy.SetItemMetadata(copy.ItemCount - 1, path);
        }
        copy.TooltipText = Ui.Tip(Tr("A copy saved under the same name in your mod replaces that file of the game for every new campaign with your mod enabled."));
        copy.ItemSelected += index =>
        {
            if (index <= 0) return;
            var path = copy.GetItemMetadata((int)index).AsString();
            _eventDocument = EventFileDocument.Open(path, "events/" + Path.GetFileName(path), isTheModsOwn: false);
            _eventSelected = "";
            OpenEventEditor(back);
        };
        fileRow.AddChild(copy);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        rows.AddChild(scroll);
        var columns = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", 24);
        scroll.AddChild(columns);
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) };
        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        left.AddThemeConstantOverride("separation", 6);
        right.AddThemeConstantOverride("separation", 6);
        columns.AddChild(left);
        columns.AddChild(right);

        var problems = Title("", 13, Ui.Colour("state.warning"));
        problems.Name = "EventProblems";
        problems.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var status = Title("", 13, Ui.Colour("text.caption"));
        status.Name = "EventStatus";
        status.AutowrapMode = TextServer.AutowrapMode.WordSmart;

        // ---- the events and their chains ----
        left.AddChild(Title("Events", 13, Ui.Colour("text.accent"), true));
        var list = new ItemList { Name = "EventList", CustomMinimumSize = new Vector2(300, 220) };
        left.AddChild(list);
        var listActions = new HFlowContainer();
        left.AddChild(listActions);
        left.AddChild(Title("Chains", 13, Ui.Colour("text.accent"), true));
        left.AddChild(Title("An arrow is an answer that leads to another event. Click an event to open it.", 12, Ui.Colour("text.caption")));
        var graph = new GraphEdit
        {
            Name = "EventChains", CustomMinimumSize = new Vector2(300, 320), ShowMenu = false, MinimapEnabled = false,
            ShowZoomLabel = false, RightDisconnects = false
        };
        left.AddChild(graph);

        var form = new VBoxContainer { Name = "EventForm", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        form.AddThemeConstantOverride("separation", 6);
        right.AddChild(form);

        void RefreshList()
        {
            list.Clear();
            foreach (var id in document.EventIds)
            {
                var title = document.Event(id)?["title"] is JsonValue t && t.TryGetValue<string>(out var s) ? s : id;
                list.AddItem($"{Tr(title)}  [{id}]");
                if (id == _eventSelected) list.Select(list.ItemCount - 1);
            }
        }

        void RefreshGraph()
        {
            foreach (var child in graph.GetChildren().OfType<GraphNode>().ToList()) { graph.RemoveChild(child); child.QueueFree(); }
            graph.ClearConnections();
            var links = document.Links();
            var ids = document.EventIds.ToList();
            foreach (var outside in links.Select(l => l.To).Where(to => !ids.Contains(to)).Distinct().ToList()) ids.Add(outside);
            // Columns by how far along a chain an event is; an event nothing leads to starts one.
            var level = ids.ToDictionary(id => id, _ => 0);
            for (var pass = 0; pass < ids.Count; pass++)
            {
                var moved = false;
                foreach (var link in links)
                    if (level.ContainsKey(link.From) && level.ContainsKey(link.To) && level[link.To] < level[link.From] + 1 && level[link.From] + 1 < ids.Count)
                    { level[link.To] = level[link.From] + 1; moved = true; }
                if (!moved) break;
            }
            var rowsAt = new Dictionary<int, int>();
            foreach (var id in ids)
            {
                var inFile = document.Event(id) is not null;
                var title = inFile && document.Event(id)!["title"] is JsonValue t && t.TryGetValue<string>(out var s) ? Tr(s) : id;
                var node = new GraphNode { Name = id, Title = title, Draggable = true, Selectable = true };
                var caption = new Label { Text = inFile ? id : id + " · " + Tr("another file") };
                caption.AddThemeColorOverride("font_color", Ui.Colour(inFile ? "text.muted" : "text.caption"));
                node.AddChild(caption);
                var colour = Ui.Colour(inFile ? "text.accent" : "text.caption");
                node.SetSlot(0, true, 0, colour, true, 0, colour);
                var row = rowsAt.GetValueOrDefault(level[id]);
                rowsAt[level[id]] = row + 1;
                node.PositionOffset = new Vector2(20 + level[id] * 240, 20 + row * 110);
                if (id == _eventSelected) node.Selected = true;
                graph.AddChild(node);
            }
            foreach (var link in links) graph.ConnectNode(link.From, 0, link.To, 0);
        }

        void RefreshChecks()
        {
            var found = document.Problems();
            problems.Text = found.Count == 0 ? "" : string.Join("\n", found.Take(8).Select(p => "• " + p)) +
                (found.Count > 8 ? "\n" + Loc.Format("…and {0} more.", found.Count - 8) : "");
            problems.Visible = found.Count > 0;
            status.Text = document.Dirty ? Tr("Unsaved changes. Save to write the file into your mod.") : Loc.Format("Saved: {0}", document.RelativePath);
        }

        void Select(string id)
        {
            _eventSelected = id;
            BuildEventForm(form, document, id, () => { RefreshList(); RefreshGraph(); RefreshChecks(); }, () => Select(_eventSelected));
            RefreshList();
            RefreshGraph();
            RefreshChecks();
        }

        list.ItemSelected += index => { if (index >= 0 && index < document.EventIds.Count) Select(document.EventIds[(int)index]); };
        graph.NodeSelected += node => { if (document.Event(node.Name) is not null && node.Name != _eventSelected) Select(node.Name); };
        listActions.AddChild(ActionButton("New event", () => Select(document.AddEvent(Tr("New event"))), 150, 38));
        listActions.AddChild(ActionButton("Duplicate", () => { if (_eventSelected.Length > 0) Select(document.DuplicateEvent(_eventSelected)); }, 140, 38));
        listActions.AddChild(ActionButton("Delete", () =>
        {
            if (_eventSelected.Length == 0) return;
            document.DeleteEvent(_eventSelected);
            Select(document.EventIds.FirstOrDefault() ?? "");
        }, 120, 38));

        rows.AddChild(problems);
        rows.AddChild(status);
        var actions = new HFlowContainer();
        rows.AddChild(actions);
        actions.AddChild(ActionButton("Save events to my mod", () =>
        {
            try
            {
                var path = document.Save(AuthorRoot);
                RefreshChecks();
                status.Text = Loc.Format("Saved to {0}. Enable your mod and start a new campaign to meet these events there.", path);
                status.TooltipText = Ui.Tip(path);
            }
            catch (Exception e) { status.Text = Tr("Could not save") + ": " + e.Message; }
        }, 260, 42, true));
        actions.AddChild(ActionButton("Undo", () => { document.Undo(); Select(_eventSelected); }, 120, 42));
        actions.AddChild(ActionButton("Redo", () => { document.Redo(); Select(_eventSelected); }, 120, 42));
        var tryIt = ActionButton("Try it in the game", () => TryEventInGame(document, _eventSelected, status), 220, 42);
        tryIt.Name = "TryEventInGame";
        tryIt.TooltipText = Ui.Tip(Tr("Puts this event in front of your country now, with the events of this file added to the running game until it ends. Nothing is saved."));
        actions.AddChild(tryIt);
        actions.AddChild(ActionButton("Open mod folder", () => { ContentWorkbench.EnsureMod(AuthorRoot); OS.ShellOpen(AuthorRoot); }, 180, 42));
        Select(_eventSelected);
    }

    /// <summary>The form of one event: what it says, when it can happen, its answers, and how a player will read it.</summary>
    private void BuildEventForm(VBoxContainer form, EventFileDocument document, string id, Action changed, Action rebuild)
    {
        foreach (var child in form.GetChildren()) child.QueueFree();
        if (document.Event(id) is not { } ev)
        {
            form.AddChild(Title("This file has no events yet. Add one with New event.", 13, Ui.Colour("text.caption")));
            return;
        }
        string Str(JsonNode node, string key) => node?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        Label read = null;
        void Set(Action<JsonObject> change) { document.Change(file => change(file[id]!.AsObject())); changed(); RefreshPreview(); }

        HBoxContainer Row(string caption)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            var label = Title(caption, 13, Ui.Colour("text.muted"));
            label.CustomMinimumSize = new Vector2(170, 0);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.AddChild(label);
            form.AddChild(row);
            return row;
        }
        LineEdit TextField(HBoxContainer row, string value, Action<string> commit)
        {
            var edit = new LineEdit { Text = value, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 32) };
            edit.TextSubmitted += text => commit(text);
            edit.FocusExited += () => { if (edit.Text != value) { value = edit.Text; commit(edit.Text); } };
            row.AddChild(edit);
            return edit;
        }

        form.AddChild(Title("This event", 13, Ui.Colour("text.accent"), true));
        var idRow = Row("Id");
        var idEdit = new LineEdit { Text = id, CustomMinimumSize = new Vector2(220, 32) };
        idRow.AddChild(idEdit);
        var idError = Title("", 12, Ui.Colour("state.negative"));
        idRow.AddChild(ActionButton("Rename", () =>
        {
            try { document.RenameEvent(id, idEdit.Text.Trim()); _eventSelected = idEdit.Text.Trim(); changed(); rebuild(); }
            catch (Exception e) { idError.Text = e.Message; }
        }, 120, 32));
        idRow.AddChild(idError);
        TextField(Row("Title"), Str(ev, "title"), text => Set(e => e["title"] = text.Trim()));
        var textRow = Row("Text");
        var body = new TextEdit
        {
            Text = Str(ev, "description"), WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 110)
        };
        var bodyWas = body.Text;
        body.FocusExited += () => { if (body.Text != bodyWas) { bodyWas = body.Text; Set(e => e["description"] = body.Text); } };
        textRow.AddChild(body);

        var pictureRow = Row("Picture");
        var picture = new OptionButton { CustomMinimumSize = new Vector2(220, 32) };
        picture.AddItem(Tr("None"));
        picture.SetItemMetadata(0, "");
        var current = Str(ev, "picture");
        foreach (var name in EventPictureNames())
        {
            picture.AddItem(ScriptVocabulary.Humanize(name));
            picture.SetItemMetadata(picture.ItemCount - 1, name);
            if (name == current) picture.Select(picture.ItemCount - 1);
        }
        pictureRow.AddChild(picture);
        var preview = new TextureRect
        {
            CustomMinimumSize = new Vector2(120, 68), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, ClipContents = true
        };
        void ShowPicture(string name)
        {
            var path = EventPictures.Resolve(name);
            preview.Texture = path.Length > 0 && ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;
        }
        ShowPicture(current);
        pictureRow.AddChild(preview);
        picture.ItemSelected += index =>
        {
            var name = picture.GetItemMetadata((int)index).AsString();
            ShowPicture(name);
            Set(e => { if (name.Length == 0) e.Remove("picture"); else e["picture"] = name; });
        };

        var audienceRow = Row("For");
        var audience = new OptionButton { CustomMinimumSize = new Vector2(220, 32) };
        var audiences = new[] { ("countries", "Countries"), ("movements", "Movements without a state"), ("all", "Both") };
        foreach (var (value, label) in audiences) audience.AddItem(Tr(label));
        audience.Select(Math.Max(0, Array.FindIndex(audiences, a => a.Item1 == (Str(ev, "for") is { Length: > 0 } f ? f : "countries"))));
        audience.ItemSelected += index => Set(e => { if (index == 0) e.Remove("for"); else e["for"] = audiences[index].Item1; });
        audienceRow.AddChild(audience);

        var weightRow = Row("How often");
        var weight = new SpinBox
        {
            MinValue = 0, MaxValue = 50, Step = 0.1, Value = ev["weight"] is JsonValue w && w.TryGetValue<double>(out var wv) ? wv : 1.0,
            CustomMinimumSize = new Vector2(120, 32)
        };
        weight.ValueChanged += value => Set(e => e["weight"] = value);
        weightRow.AddChild(weight);
        weightRow.AddChild(Title("1 is an ordinary event; 0 only comes by a chain.", 12, Ui.Colour("text.caption")));

        form.AddChild(Title("When it can happen", 13, Ui.Colour("text.accent"), true));
        var conditions = new ScriptBlockEditor { Name = "EventConditions", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        conditions.Setup(ScriptBlockEditor.BlockMode.Conditions, ev["trigger"] as JsonObject, block =>
            Set(e => { if (block.Count == 0) e.Remove("trigger"); else e["trigger"] = block; }), _campaign);
        form.AddChild(conditions);

        form.AddChild(Title("Answers", 13, Ui.Colour("text.accent"), true));
        var options = ev["options"] as JsonArray ?? new JsonArray();
        var otherEvents = EventCatalog.All.Select(d => d.Id).Where(other => !document.EventIds.Contains(other)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        for (var i = 0; i < options.Count; i++)
        {
            var index = i;
            var option = options[i] as JsonObject ?? new JsonObject();
            void SetOption(Action<JsonObject> change) => Set(e => change(e["options"]![index]!.AsObject()));
            var card = new PanelContainer { Name = "Answer" + (i + 1) };
            card.AddThemeStyleboxOverride("panel", Ui.ChromeBox("surface.inset", 0.9f, "text.accent", 0.35f, cornerRadius: 3, borderWidth: 1, padX: 12, padY: 10));
            form.AddChild(card);
            var inner = new VBoxContainer();
            inner.AddThemeConstantOverride("separation", 6);
            card.AddChild(inner);
            HBoxContainer CardRow(string caption)
            {
                var row = new HBoxContainer();
                row.AddThemeConstantOverride("separation", 8);
                var label = Title(caption, 13, Ui.Colour("text.muted"));
                label.CustomMinimumSize = new Vector2(150, 0);
                row.AddChild(label);
                inner.AddChild(row);
                return row;
            }
            var titleRow = CardRow(Loc.Format("Answer {0}", i + 1));
            TextField(titleRow, Str(option, "title"), text => SetOption(o => o["title"] = text.Trim()));
            titleRow.AddChild(ActionButton("Remove", () =>
            {
                if (options.Count <= 1) return;
                Set(e => e["options"]!.AsArray().RemoveAt(index));
                rebuild();
            }, 110, 32));
            TextField(CardRow("What it says"), Str(option, "consequence"), text => SetOption(o => { if (text.Trim().Length == 0) o.Remove("consequence"); else o["consequence"] = text.Trim(); }));
            inner.AddChild(Title("Effects", 12, Ui.Colour("text.caption"), true));
            var effects = new ScriptBlockEditor { Name = "AnswerEffects" + (i + 1), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            effects.Setup(ScriptBlockEditor.BlockMode.Effects, option["effects"] as JsonObject, block => SetOption(o => o["effects"] = block), _campaign);
            inner.AddChild(effects);

            var thenRow = CardRow("Then");
            var next = new OptionButton { CustomMinimumSize = new Vector2(260, 32) };
            next.AddItem(Tr("the story ends here"));
            next.SetItemMetadata(0, "");
            var nextId = Str(option, "next");
            foreach (var target in document.EventIds.Where(e => e != id).Concat(otherEvents))
            {
                var label = document.Event(target)?["title"] is JsonValue t && t.TryGetValue<string>(out var s) ? $"{Tr(s)}  [{target}]" : target;
                next.AddItem(label);
                next.SetItemMetadata(next.ItemCount - 1, target);
                if (target == nextId) next.Select(next.ItemCount - 1);
            }
            if (nextId.Length > 0 && next.Selected == 0)
            {
                next.AddItem(nextId + " · " + Tr("not found"));
                next.SetItemMetadata(next.ItemCount - 1, nextId);
                next.Select(next.ItemCount - 1);
            }
            next.ItemSelected += chosen =>
            {
                var target = next.GetItemMetadata((int)chosen).AsString();
                SetOption(o => { if (target.Length == 0) { o.Remove("next"); o.Remove("next_days"); } else o["next"] = target; });
            };
            thenRow.AddChild(next);
            var days = new SpinBox
            {
                MinValue = 0, MaxValue = 3650, Step = 1, Value = option["next_days"] is JsonValue d && d.TryGetValue<int>(out var dv) ? dv : 0,
                CustomMinimumSize = new Vector2(100, 32)
            };
            days.ValueChanged += value => SetOption(o => { if (value <= 0) o.Remove("next_days"); else o["next_days"] = (int)value; });
            thenRow.AddChild(days);
            thenRow.AddChild(Title("days later", 13, Ui.Colour("text.muted")));
        }
        form.AddChild(ActionButton("Add an answer", () =>
        {
            Set(e =>
            {
                if (e["options"] is not JsonArray list) e["options"] = list = new JsonArray();
                list.Add(new JsonObject { ["title"] = Tr("New answer"), ["effects"] = new JsonObject() });
            });
            rebuild();
        }, 200, 38));

        form.AddChild(Title("How a player reads it", 13, Ui.Colour("text.accent"), true));
        read = Title("", 13, Ui.Colour("text.bright"));
        read.Name = "EventPreview";
        read.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        form.AddChild(read);

        void RefreshPreview()
        {
            if (read is null || document.Event(id) is not { } now) return;
            var lines = new List<string> { Tr(Str(now, "title")).ToUpper(Loc.Culture), Tr(Str(now, "description")) };
            var when = ScriptVocabulary.DescribeConditions(now["trigger"] as JsonObject);
            lines.Add(when.Count == 0 ? Tr("Can happen to any country it is for.") : Tr("When:") + " " + string.Join("; ", when));
            if (now["options"] is JsonArray answers)
                foreach (var answer in answers.OfType<JsonObject>())
                {
                    lines.Add("");
                    var consequence = Str(answer, "consequence");
                    lines.Add("▸ " + Tr(Str(answer, "title")) + (consequence.Length > 0 ? " — " + Tr(consequence) : ""));
                    foreach (var effect in ScriptVocabulary.DescribeEffects(answer["effects"] as JsonObject, out _)) lines.Add("    • " + effect);
                    var then = Str(answer, "next");
                    if (then.Length > 0)
                    {
                        var after = answer["next_days"] is JsonValue d && d.TryGetValue<int>(out var n) && n > 0 ? Loc.Format("{0} days later", n) : Tr("at once");
                        lines.Add("    → " + Loc.Format("then «{0}», {1}", then, after));
                    }
                }
            read.Text = string.Join("\n", lines);
        }
        RefreshPreview();
    }

    /// <summary>The event files of a mod, newest name order: what the file list offers.</summary>
    private static List<(string Path, string Relative)> EventFilesOf(string modRoot)
    {
        var folder = Path.Combine(modRoot ?? "", "events");
        if (!Directory.Exists(folder)) return new();
        return Directory.EnumerateFiles(folder, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p => (p, "events/" + Path.GetFileName(p))).ToList();
    }

    /// <summary>Event files of the base game and the enabled mods, to start a file of one's own from.</summary>
    private IEnumerable<(string Path, string Label)> EventSources()
    {
        var baseFolder = GameDataLoader.DataFolder("events");
        if (baseFolder is not null && Directory.Exists(baseFolder))
            foreach (var path in Directory.EnumerateFiles(baseFolder, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                yield return (path, Tr("Game") + DealOrForce.Simulation.Loc.Colon + Path.GetFileName(path));
        foreach (var package in _modLoader.Packages)
        {
            var folder = Path.Combine(package.PhysicalRoot, "events");
            if (!Directory.Exists(folder) || string.Equals(Path.GetFullPath(package.PhysicalRoot), Path.GetFullPath(AuthorRoot), StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var path in Directory.EnumerateFiles(folder, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                yield return (path, (package.Manifest?.Id ?? Path.GetFileName(package.PhysicalRoot)) + DealOrForce.Simulation.Loc.Colon + Path.GetFileName(path));
        }
    }

    /// <summary>Names of the event pictures the game has (gfx/events/event_&lt;name&gt;.jpg), for the picture list.</summary>
    private static IReadOnlyList<string> EventPictureNames()
    {
        var names = new SortedSet<string>(EventPictures.Table.Values.Where(v => !v.Contains('/')), StringComparer.OrdinalIgnoreCase);
        foreach (var file in DirAccess.GetFilesAt("res://game/gfx/events"))
        {
            var name = file.Replace(".import", "").Replace(".remap", "");
            if (!name.StartsWith("event_", StringComparison.Ordinal) || !name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) continue;
            names.Add(name[6..^4]);
        }
        return names.ToList();
    }

    private void AskEventFileName(Action back)
    {
        var dialog = new ConfirmationDialog { Name = "NewEventFile", Title = Tr("New file"), Exclusive = true, OkButtonText = Tr("Create") };
        var column = new VBoxContainer();
        column.AddChild(Title("A name for the file: letters, digits and underscores.", 13, Ui.Colour("text.muted")));
        var name = new LineEdit { Text = "my_events", CustomMinimumSize = new Vector2(320, 32) };
        column.AddChild(name);
        dialog.AddChild(column);
        dialog.Confirmed += () =>
        {
            _eventDocument = EventFileDocument.Create(name.Text);
            _eventSelected = _eventDocument.AddEvent(Tr("New event"));
            dialog.QueueFree();
            OpenEventEditor(back);
        };
        dialog.Canceled += () => { dialog.QueueFree(); OpenEventEditor(back); };
        _authorCanvas.AddChild(dialog);
        dialog.PopupCentered();
        Ui.FocusInputIfDesktop(name);
    }

    /// <summary>
    /// Put the event in front of the player's country now. The file's events join the running game's catalogue,
    /// so its chains lead where they say; nothing is saved, and a new campaign starts with the catalogue as the
    /// enabled mods have it. Done in the world's write window: the catalogue is read on the simulation thread.
    /// </summary>
    private void TryEventInGame(EventFileDocument document, string id, Label status)
    {
        if (_networkConnected) { status.Text = Tr("Not in a network game: the other players would not have this event."); return; }
        var errors = new List<string>();
        var definition = EventCatalog.Read(document.Text, errors).FirstOrDefault(d => d.Id == id);
        if (definition is null || errors.Count > 0)
        {
            status.Text = Tr("The file has problems to fix first.") + (errors.Count > 0 ? " " + errors[0] : "");
            return;
        }
        if (_campaign.Player is null) { status.Text = Tr("Choose a country first: the event is put in front of it."); return; }
        PendingCampaignEvent raised = null;
        void Apply(Campaign campaign)
        {
            EventCatalog.Load(document.Text, new List<string>());
            raised = EventSystem.RaiseDefinition(campaign, campaign.Player.Id, definition);
        }
        if (_simRunner.IsActive && ReferenceEquals(_simRunner.Campaign, _campaign) && !_campaign.AccessGate.IsWriterHeldByCurrentThread)
            _simRunner.RunWrite(Apply);
        else Apply(_campaign);
        if (raised is null)
        {
            status.Text = Tr("Your country already has an event waiting. Answer it, then try again.");
            return;
        }
        // The window closes so the event can be answered; the file stays open in the editor for later.
        CloseAuthorWindow();
        Refresh();
    }
}
