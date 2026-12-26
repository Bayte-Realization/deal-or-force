using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class ReformPanel
    {
        private string _savedRoot;
        private string _tag;

        private void FillCountries()
        {
            foreach (var country in ScenarioHistoryDraft.MapRoster().OrderBy(row => row.Tag, StringComparer.Ordinal))
            {
                var name = Loc.GetOr("country." + country.Tag + ".name", country.Name);
                _names[country.Tag] = country.Tag + "  ·  " + name;
            }
            _tag = _names.ContainsKey(_starter.Tag) ? _starter.Tag : _names.Keys.FirstOrDefault();
            Filter("");
        }

        private void Filter(string term)
        {
            _country.Clear();
            var selected = -1;
            foreach (var (tag, name) in _names)
            {
                if (!name.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
                _country.AddItem(name);
                var index = _country.ItemCount - 1;
                _country.SetItemMetadata(index, tag);
                if (term.Equals(tag, StringComparison.OrdinalIgnoreCase) || tag == _tag) selected = index;
            }
            _country.Disabled = _country.ItemCount == 0;
            if (_country.ItemCount == 1) selected = 0;
            _country.Select(selected);
            if (selected >= 0) _tag = _country.GetItemMetadata(selected).AsString();
        }

        private void BindInputs()
        {
            _search.TextChanged += term => { Filter(term.Trim()); Refresh(); };
            _country.ItemSelected += index =>
            {
                _tag = _country.GetItemMetadata((int)index).AsString();
                Refresh();
            };
            foreach (var input in new[] { _id, _english, _russian }) input.TextChanged += _ => Refresh();
            _grant.ItemSelected += _ => Refresh();
            _ai.ItemSelected += _ => Refresh();
        }

        private OneReformDraft Current => new(_id.Text.Trim(), _tag, _english.Text.Trim(), _russian.Text.Trim(),
            _grant.Selected + 1, _ai.Selected);

        private void Refresh()
        {
            var draft = Current;
            _game._authorDirty = draft != _starter;
            var russian = Loc.Language == "russian";
            _title.Text = russian ? draft.Russian : draft.English;
            _fund.Text = draft.Outcome(russian ? "russian" : "english", 0);
            _check.Disabled = _create.Disabled = _country.Selected < 0;
            if (_country.Selected < 0) Status(Loc.Get("scenario.sheet.unknown"), true);
            else Status(Text("priority"));
        }

        private void Status(string text, bool warning = false)
        {
            _status.Text = text;
            _status.AddThemeColorOverride("font_color", Ui.Colour(warning ? "state.warning" : "text.caption"));
            if (_status.GetParent() is ScrollContainer report) report.ScrollVertical = 0;
        }

        private OneReformWorkspace Workspace()
        {
            var installed = _game._modLoader?.AvailableMods ?? Array.Empty<ModPackage>();
            var active = _game._modLoader?.Packages ?? Array.Empty<ModPackage>();
            var reserved = installed.Select(p => p.Manifest.Id).Concat(ModPlatform.ReadSelection().Mods.Keys);
            var order = active.Select(p => (p.Manifest.Id, p.PhysicalRoot)).ToArray();
            return new OneReformWorkspace(_game.AuthorModsRoot, reserved, order);
        }

        private void Run(bool save)
        {
            try
            {
                var workspace = Workspace();
                var draft = Current;
                if (_savedRoot is not null)
                {
                    workspace.CheckSaved(draft);
                    Status(Loc.Format("studio.reform.verified_fmt", draft.EventFile));
                }
                else if (save)
                {
                    _savedRoot = workspace.Create(draft);
                    AfterSave(draft);
                }
                else
                {
                    _ = workspace.Check(draft);
                    Status(Loc.Format("studio.reform.ready_fmt", draft.EventFile));
                }
            }
            catch (OneReformProblem problem) { Status(problem.Message, true); }
            catch (Exception) { Status(Text("write_error"), true); }
        }

        private void AfterSave(OneReformDraft draft)
        {
            _game._authorDirty = false;
            foreach (var field in new[] { _id, _search, _english, _russian }) field.Editable = false;
            foreach (var menu in new[] { _country, _grant, _ai }) menu.Disabled = true;
            _check.Text = Text("check_saved");
            _open.Visible = true;
            _create.Visible = false;
            Status(Loc.Format("studio.reform.saved_fmt", draft.Id, draft.Tag));
            _game.PlayStrategicCue("ui_select");
        }

        private void OpenSaved()
        {
            if (_savedRoot is null) return;
            var filename = Path.GetFileName(Current.EventFile);
            if (!ModStudioDocument.TryLoadFromMod(_savedRoot, ModStudioCategory.Event, filename, out _, out _))
            {
                Status(Text("write_error"), true);
                return;
            }
            _game._authorSelectedRoot = _savedRoot;
            _game.OpenModContentStudio(ModStudioCategory.Event);
            var index = _game._studioSavedFiles.ToList().IndexOf(filename);
            if (index < 0) return;
            _game._studioSavedSelect.Select(index);
            _game.LoadSelectedStudioEntry();
        }
    }
}
