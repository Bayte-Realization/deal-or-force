using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using Godot;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private bool Changed(LineEdit field) => field.Text != _areaBefore[field];

        private void ShowAreas()
        {
            if (!Flush()) return;
            try
            {
                var place = new Draft.Location(_tag, _areaChoice.GetValueOrDefault(_tag));
                OpenArea(place);
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        private void OpenArea(Draft.Location place)
        {
            var rows = _draft.Regions(place.Tag);
            if (rows.Count == 0) throw new InvalidDataException(AreaKey("no_regions"));
            _regions.Clear();
            foreach (var region in rows)
            {
                _regions.AddItem(region.Id + "  ·  " + Loc.Get(region.Name));
                _regions.SetItemMetadata(_regions.ItemCount - 1, region.Id);
            }
            var selected = rows.FirstOrDefault(r => r.Id == place.State);
            var next = new Draft.Location(place.Tag, selected.Id ?? rows[0].Id);
            var data = _draft.ReadArea(next);
            if (next.Tag != _tag)
            {
                _tag = next.Tag;
                _countrySearch.Text = "";
                Filter(_country, "", ChangeCountry);
            }
            _current = "";
            SetMode("area");
            LoadArea(next, data);
        }

        private void ChooseRegion(int index)
        {
            if (_changing || !_areas.Visible || index < 0 || index >= _regions.ItemCount) return;
            var next = new Draft.Location(_place.Tag, _regions.GetItemMetadata(index).AsString());
            if (!ApplyArea()) { Select(_regions, _place.State); return; }
            try { LoadArea(next, _draft.ReadArea(next)); }
            catch (Exception ex) { Select(_regions, _place.State); Status(ex.Message, true); }
        }

        private void LoadArea(Draft.Location place, Draft.Area data, string preview = null)
        {
            _changing = true;
            try
            {
                _area = data;
                _place = place;
                _lastChange = preview;
                _areaChoice[place.Tag] = place.State;
                _areaCountry.Text = _labels[place.Tag];
                Select(_regions, place.State);
                Display(_population, data.Residents.Population?.ToString(Loc.Culture));
                Display(_literacy, Percent(data.Residents.Literacy));
                Display(_urban, Percent(data.Residents.Urbanization));
                Display(_infrastructure, data.Buildings.Infrastructure.ToString(Loc.Culture));
                Display(_industry, data.Buildings.CivilianIndustry.ToString(Loc.Culture));
                Display(_capital, data.Capital?.Name);
                Display(_latitude, data.Capital?.Latitude.ToString("R", Loc.Culture));
                Display(_longitude, data.Capital?.Longitude.ToString("R", Loc.Culture));
            }
            finally { _changing = false; }
            RefreshDetails();
            Refresh();
        }

        private void Display(LineEdit input, string text) => _areaBefore[input] = input.Text = text ?? "";

        private static string Percent(float? value) =>
            value.HasValue ? (value.Value * 100f).ToString("0.#####", Loc.Culture) : "";

        private static float DecimalField(LineEdit field, string key)
        {
            var raw = field.Text.Trim().Replace(',', '.');
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value))
                return value;
            throw new InvalidDataException(AreaKey(key));
        }

        private static long WholeNumber(LineEdit field, string key, long maximum)
        {
            var raw = field.Text.Trim().Replace(" ", "").Replace("\u00A0", "").Replace("\u202F", "");
            if (long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value <= maximum)
                return value;
            throw new InvalidDataException(AreaKey(key));
        }

        private Draft.Area FormArea()
        {
            var old = _area.Residents;
            var residents = new Draft.Residents(
                Changed(_population) ? WholeNumber(_population, "population_error", long.MaxValue) : old.Population,
                Changed(_literacy) ? DecimalField(_literacy, "percent_error") / 100f : old.Literacy,
                Changed(_urban) ? DecimalField(_urban, "percent_error") / 100f : old.Urbanization);
            var works = new Draft.Buildings(
                (int)WholeNumber(_infrastructure, "level_error", int.MaxValue),
                (int)WholeNumber(_industry, "level_error", int.MaxValue));
            var seat = _area.Capital;
            if (Changed(_capital) || Changed(_latitude) || Changed(_longitude))
                seat = new Draft.Capital(_capital.Text.Trim(), DecimalField(_latitude, "coordinates_error"),
                    DecimalField(_longitude, "coordinates_error"));
            return new(residents, works, seat);
        }

        private bool ApplyArea()
        {
            if (!PendingArea) return true;
            try
            {
                var next = FormArea();
                var changed = _draft.EditArea(_place, _area, next);
                LoadArea(_place, next, changed ? Differences() : null);
                return true;
            }
            catch (Exception ex) { Status(ex.Message, true); return false; }
        }

        private void Step(bool redo)
        {
            try
            {
                if (PendingArea) { LoadArea(_place, _area); return; }
                var where = redo ? _draft.RedoRegion() : _draft.UndoRegion();
                OpenArea(where);
                Status(Loc.Format(redo ? "scenario.area.redone_fmt" : "scenario.area.undone_fmt", where.State));
            }
            catch (Exception ex) { Status(ex.Message, true); }
        }

        private void AreaFile(bool capital)
        {
            if (!ApplyArea()) return;
            var category = capital ? "capitals" : "states";
            var file = _draft.RegionFile(_place, capital);
            if (file is null) { Status(AreaKey("no_regions"), true); return; }
            Switch(category, file);
            Search(capital ? _place.Tag : _place.State);
        }
    }
}
