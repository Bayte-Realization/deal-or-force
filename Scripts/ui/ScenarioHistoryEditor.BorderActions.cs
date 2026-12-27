using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;
using Position = DealOrForce.Simulation.ScenarioBorderMap.Position;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private static string Selected(OptionButton menu) => menu.Selected < 0
            ? "" : menu.GetItemMetadata(menu.Selected).AsString();

        private static void Option(OptionButton menu, string text, string value)
        {
            menu.AddItem(text);
            menu.SetItemMetadata(menu.ItemCount - 1, value);
        }

        private string[] ActivePackages() =>
            _game._modLoader?.Packages.Select(p => p.PhysicalRoot).ToArray() ?? Array.Empty<string>();

        private void ConfigureMaps(string mapId)
        {
            _mapFormat.Clear();
            _targetFormat.Clear();
            foreach (var map in MapCatalog.AvailableMaps.Where(item => item.IsPlayable))
            {
                var name = map.LocalizedName(Loc.Language);
                Option(_mapFormat, name, map.Id);
                if (map.Id != mapId) Option(_targetFormat, name, map.Id);
            }
            Select(_mapFormat, mapId);
            _centre.Text = Loc.Format("scenario.border.focus_fmt", _tag);
        }

        private async void LoadBorders(string mapId)
        {
            if (_borderBusy || !Live) return;
            if (!Flush())
            {
                if (_borderMap is not null) Select(_mapFormat, _borderMap.MapId);
                return;
            }
            _current = "";
            SetMode("borders");
            _selected = 0;
            _borderBusy = true;
            _borderMap = null;
            _borderCanvas.PresentBorders(null);
            _borderCanvas.Hide();
            ConfigureMaps(mapId);
            Refresh();
            Status(Loc.Get("Preparing map"));
            try
            {
                var request = _draft.BorderInput(mapId, ActivePackages());
                var map = await Task.Run(() => new ScenarioBorderMap(request));
                if (!Live) return;
                _borderMap = map;
                _borderCanvas.PresentBorders(map, _politicalLayer.Selected == 1);
                _borderCanvas.Show();
                _borderBusy = false;
                Refresh();
                FocusActor();
            }
            catch (Exception ex) { BorderFailure(ex); }
        }

        private void BorderFailure(Exception ex)
        {
            if (!Live) return;
            _borderBusy = false;
            Refresh();
            Status(ex is InvalidDataException ? ex.Message : Border("failed"), true);
        }

        private void FocusActor()
        {
            if (_borderMap is null) return;
            var actor = _borderMap.Countries.FirstOrDefault(c => c.Tag == _tag);
            if (actor is null) return;
            var cluster = Enumerable.Range(1, _borderMap.Surface.ProvinceCount)
                .Where(id => _borderMap.OwnerAt(id) == actor.MapIndex).ToArray();
            if (cluster.Length > 0) ChooseProvince(cluster[cluster.Length / 2], true);
            else { _borderCanvas.Fit(); Status(Border("pick_land")); }
        }

        private void FindProvince() => ChooseProvince(int.TryParse(_province.Text, out var id) ? id : 0, true);
        private void TapProvince(int id) => ChooseProvince(id, false);

        private void ChooseProvince(int id, bool centre)
        {
            if (_borderMap is null || _borderBusy) return;
            if (PendingBorder || !_borderMap.IsLand(id))
            {
                _borderCanvas.HighlightBorder(_selected);
                Status(Border(PendingBorder ? "pending" : "pick_land"), true);
                return;
            }
            var position = _borderMap.Read(id);
            bool empty = _draft.HasUnclaimedGround && position is { Owner: "UNORG", Controller: "UNORG" };
            if (!empty && (!_labels.ContainsKey(position.Owner) || !_labels.ContainsKey(position.Controller)))
            {
                _borderCanvas.HighlightBorder(_selected);
                Status(Border("unavailable"), true);
                return;
            }
            _selected = id;
            if (centre) _borderCanvas.CentreBorder(id);
            _previous = position;
            _province.Text = id.ToString(Loc.Culture);
            ResetBorderChoices();
        }

        private void ResetBorderChoices()
        {
            _choosing = true;
            try
            {
                _ownerFilter.Text = _holderFilter.Text = "";
                FillBorder(_ownerList, "", _previous.Owner);
                var held = string.Equals(_previous.Owner, _previous.Controller, StringComparison.OrdinalIgnoreCase);
                FillBorder(_holderList, "", held ? "=" : _previous.Controller);
            }
            finally { _choosing = false; }
            Refresh();
        }

        private void FilterBorder(OptionButton menu, string term)
        {
            if (_choosing) return;
            FillBorder(menu, term.Trim(), Selected(menu));
            RefreshBorderChoice();
        }

        private void FillBorder(OptionButton menu, string term, string selected)
        {
            menu.Clear();
            if (menu == _holderList && term.Length == 0) Option(menu, Border("same"), "=");
            if (menu == _ownerList && _draft.HasUnclaimedGround)
            {
                var vacant = Border("unclaimed");
                if (vacant.Contains(term, StringComparison.OrdinalIgnoreCase)) Option(menu, vacant, "UNORG");
            }
            foreach (var (tag, name) in _labels)
                if (name.Contains(term, StringComparison.OrdinalIgnoreCase)) Option(menu, name, tag);
            menu.Disabled = menu.ItemCount == 0;
            if (menu.ItemCount == 1) menu.Select(0);
            else Select(menu, _labels.ContainsKey(term) || term.Equals("UNORG", StringComparison.OrdinalIgnoreCase)
                ? term.ToUpperInvariant() : selected?.ToUpperInvariant());
        }

        private void RefreshBorderChoice()
        {
            if (!_choosing) Refresh();
        }

        private Position Proposed()
        {
            var owner = Selected(_ownerList);
            if (owner == "UNORG") return new(owner, owner);
            var controller = Selected(_holderList);
            return new(owner, controller == "=" ? owner : controller);
        }
    }
}
