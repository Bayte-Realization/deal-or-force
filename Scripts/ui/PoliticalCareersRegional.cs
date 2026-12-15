using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private RegionalPoliticsPanel _regionalPoliticsPanel;
    private Action _leaveRegionalPreview;

    private bool HasOwnRegionalRequest(Nation n) => n is not null && _campaign?.Player?.Id == n.Id &&
        !ObserverUiRules.IsObserving(_campaign, _observerMode) && RegionalPolitics.HasPendingAnswer(_campaign, n);

    private static void SetRegionalIndicator(Button button, string key, bool pending)
    {
        if (!IsInstanceValid(button)) return;
        var title = Loc.Get(key);
        if (pending) title = "!  " + title;
        if (button.Text != title) button.Text = title;
    }

    // Keep the workspace's input shield over the map. A tap can leave the preview,
    // but cannot issue an order. Restore the camera even when Escape dismisses the layer.
    private void PreviewPoliticalRegion(int region, string name)
    {
        if (_leaveRegionalPreview is not null || !IsInstanceValid(_globe) ||
            _campaign is not { } c || !c.TryEnterRead(16, true)) return;
        try
        {
            if (c.StateByMapIndex(region) is null || c.ProvinceMap is not { } map) return;
            var provinces = map.ProvincesOfState(region);
            if (provinces.Length == 0) return;
            var shade = _stateAffairsLayer.GetChildren().OfType<ColorRect>().FirstOrDefault();
            if (shade is null) return;
            // Average only this region's provinces, unwrapping islands at the date line.
            float latitude = 0, longitude = 0, origin = map.CenterOf(provinces[0]).Longitude;
            foreach (var id in provinces)
            {
                var center = map.CenterOf(id);
                latitude += center.Latitude;
                longitude += Mathf.Wrap(center.Longitude - origin, -180f, 180f);
            }
            latitude /= provinces.Length;
            longitude = Mathf.Wrap(origin + longitude / provinces.Length, -180f, 180f);
            var camera = _globe.DirectorViewNow;
            var tint = shade.Color;
            var back = ActionButton(Loc.Get("Back") + "  ·  " + name, EndRegionalPreview, 0, CareersButtonHeight, true);
            back.Name = "RegionalReturn";
            back.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _stateAffairsLayer.AddChild(back);
            back.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterTop);
            back.OffsetLeft = -210;
            back.OffsetRight = 210;
            back.OffsetTop = Math.Max(86, _stateAffairsLayer.Size.Y * .14f);
            back.OffsetBottom = back.OffsetTop + CareersButtonHeight;
            _leaveRegionalPreview = () =>
            {
                if (IsInstanceValid(back)) back.QueueFree();
                if (IsInstanceValid(shade)) shade.Color = tint;
                if (IsInstanceValid(_careersPanel)) _careersPanel.Show();
                if (IsInstanceValid(_globe) && _campaign == c)
                    _globe.FocusOn(camera.Latitude, camera.Longitude, camera.Distance);
            };
            _careersPanel.Hide();
            shade.Color = Colors.Transparent;
            _globe.FocusOn(latitude, longitude, 6.2f);
        }
        finally { c.ExitRead(); }
    }

    private void EndRegionalPreview()
    {
        var leave = _leaveRegionalPreview;
        _leaveRegionalPreview = null;
        leave?.Invoke();
    }

    // The full country can have hundreds of regions. Only a page of buttons, one dossier
    // and its current responses are mounted. Search operates on the last read-only view.
    private sealed class RegionalPoliticsPanel
    {
        private const int PageSize = 10;
        private readonly DealOrForceGame _game;
        private readonly Campaign _world;
        private readonly Nation _country;
        private readonly bool _own;
        private readonly VBoxContainer _index, _choices;
        private readonly ScrollContainer _indexScroll;
        private readonly LineEdit _filter;
        private readonly HBoxContainer _pager;
        private readonly Button _previous, _next, _map;
        private readonly Button[] _slots = new Button[PageSize];
        private readonly int[] _ids = new int[PageSize];
        private readonly Label _counter, _name, _status, _clock, _sponsor, _detail, _history;
        private readonly VBoxContainer _overview;
        private readonly HBoxContainer _partner;
        private readonly ColorRect _stripe;
        private readonly RegionalIndicators _indicators;
        private readonly List<RegionalPoliticsView> _filtered = new();
        private readonly List<(string Id, int Region, int OpenDay, Button Button, Label Detail, Label Refusal)> _responses = new();
        private IReadOnlyList<RegionalPoliticsView> _all = Array.Empty<RegionalPoliticsView>();
        private int _selected = -1, _page;

        internal RegionalPoliticsPanel(DealOrForceGame game, Campaign world, Nation country, bool own)
        {
            _game = game;
            _world = world;
            _country = country;
            _own = own;
            _index = new VBoxContainer
            {
                Name = "RegionalIndex", SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsStretchRatio = .32f, SizeFlagsVertical = SizeFlags.ExpandFill
            };
            _index.AddThemeConstantOverride("separation", 6);
            game._careersBody.AddChild(_index);
            game._careersBody.MoveChild(_index, 0);
            _filter = Placeholder(new LineEdit
            {
                Name = "RegionalSearch", ClearButtonEnabled = true, CustomMinimumSize = new Vector2(0, CareersButtonHeight)
            }, "regional_ui.search");
            _filter.TextChanged += _ => { _page = 0; _indexScroll.ScrollVertical = 0; Filter(); };
            _index.AddChild(_filter);
            var rows = CareersScroll(_index, "RegionalRows", 1f, out _indexScroll);
            for (int i = 0; i < PageSize; i++)
            {
                int slot = i;
                _ids[i] = -1;
                var button = game.CareersButton(rows, "RegionalSlot" + i, "", () => Select(_ids[slot]));
                button.Alignment = HorizontalAlignment.Left;
                button.CustomMinimumSize = new Vector2(0, Math.Max(52, CareersButtonHeight));
                _slots[i] = button;
            }
            _pager = new HBoxContainer();
            _index.AddChild(_pager);
            _previous = game.CareersButton(_pager, "RegionalPrevious", "‹", () => { _page--; _indexScroll.ScrollVertical = 0; DisplayPage(); });
            _counter = CareersText(_pager, "", "text.caption", 12);
            _counter.HorizontalAlignment = HorizontalAlignment.Center;
            _counter.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            _next = game.CareersButton(_pager, "RegionalNext", "›", () => { _page++; _indexScroll.ScrollVertical = 0; DisplayPage(); });

            var panel = game._careersDetails;
            _overview = CareersCard(panel, "text.accent");
            var header = new HBoxContainer();
            _overview.AddChild(header);
            _name = CareersText(header, "", "text.bright", 21);
            _name.Name = "RegionalName";
            _name.SizeFlagsStretchRatio = 2f;
            _map = game.CareersButton(header, "RegionalMap", "Show region on map",
                () => game.PreviewPoliticalRegion(_selected, _name.Text));
            var status = new HBoxContainer();
            _overview.AddChild(status);
            _status = CareersText(status, "", "text.accent", 15);
            _status.Name = "RegionalStatus";
            _clock = CareersText(status, "", "state.warning", 14);
            _clock.Name = "RegionalDeadline";
            _clock.HorizontalAlignment = HorizontalAlignment.Right;
            _partner = new HBoxContainer();
            _partner.AddThemeConstantOverride("separation", 10);
            _overview.AddChild(_partner);
            _stripe = new ColorRect
            {
                Name = "RegionalStripe", CustomMinimumSize = new Vector2(7, 18),
                MouseFilter = MouseFilterEnum.Ignore
            };
            _partner.AddChild(_stripe);
            _sponsor = CareersText(_partner, "", "text.bright", 15);
            _sponsor.Name = "RegionalSponsor";
            _indicators = new RegionalIndicators(_overview);
            _detail = CareersText(_overview, "");
            _detail.Name = "RegionalDetail";
            _choices = new VBoxContainer { Name = "RegionalResponses" };
            _choices.AddThemeConstantOverride("separation", 6);
            panel.AddChild(_choices);
            _history = CareersText(panel, "", "text.caption", 13);
            _history.Name = "RegionalHistory";
        }

        internal void Close()
        {
            if (!IsInstanceValid(_index)) return;
            _index.GetParent()?.RemoveChild(_index);
            _index.QueueFree();
        }

        internal void Refresh()
        {
            bool enabled = RegionalPolitics.Enabled(_world);
            _all = enabled ? RegionalPolitics.Views(_world, _country) : Array.Empty<RegionalPoliticsView>();
            _index.Visible = _all.Count > 0;
            _filter.Visible = _all.Count > PageSize;
            _overview.Visible = _choices.Visible = _all.Count > 0;
            if (_all.Count == 0)
            {
                _history.Text = Loc.Get(!enabled ? "This mechanic is disabled in this scenario."
                    : _country.Movement is not null || _country.Population <= 0 || _country.Landless
                        ? "career.need_country" : "regional_ui.pending");
                _history.Show();
                return;
            }
            Filter();
            var view = _all.FirstOrDefault(x => x.Region == _selected) ?? _all[0];
            Paint(view);
        }

        private void Filter()
        {
            _filtered.Clear();
            var pattern = _filter.Visible ? _filter.Text.Trim() : "";
            foreach (var row in _all)
                if (pattern.Length == 0 || row.Name.Contains(pattern, StringComparison.CurrentCultureIgnoreCase))
                    _filtered.Add(row);
            _page = Math.Clamp(_page, 0, Math.Max(0, (_filtered.Count - 1) / PageSize));
            DisplayPage();
        }

        private void DisplayPage()
        {
            _pager.Visible = _filtered.Count > PageSize || _filtered.Count == 0;
            _previous.Disabled = _page == 0;
            _next.Disabled = (_page + 1) * PageSize >= _filtered.Count;
            _counter.Text = _filtered.Count == 0 ? "0" : $"{_page + 1}/{(_filtered.Count + PageSize - 1) / PageSize}";
            for (int i = 0; i < PageSize; i++)
            {
                int pos = _page * PageSize + i;
                if (pos >= _filtered.Count || _ids[i] != _filtered[pos].Region)
                    _slots[i].Name = "RegionalSlot" + i;
            }
            for (int i = 0; i < PageSize; i++)
            {
                int pos = _page * PageSize + i;
                var b = _slots[i];
                b.Visible = pos < _filtered.Count;
                if (!b.Visible) { _ids[i] = -1; continue; }
                var view = _filtered[pos];
                if (_ids[i] != view.Region)
                {
                    _ids[i] = view.Region;
                    b.Name = "RegionalProvince" + view.Region;
                    ApplyLedgerButtonState(b, view.Region == _selected);
                }
                var second = view.CanAnswer || view.Active ? view.Status :
                    Loc.Get("regional_ui.employment") + "  " + Fmt.Percent(view.EmploymentNow);
                var caption = view.Name + "\n" + second;
                if (b.Text != caption) b.Text = caption;
            }
        }

        private void Select(int region)
        {
            if (_world != _game._campaign || !_world.TryEnterRead(16, true)) return;
            try
            {
                var view = _all.FirstOrDefault(x => x.Region == region);
                if (view is null) return;
                _game._careersScroll.ScrollVertical = 0;
                Paint(view);
            }
            finally { _world.ExitRead(); }
        }

        private void Paint(RegionalPoliticsView view)
        {
            if (view.Region != _selected)
            {
                _selected = view.Region;
                for (int i = 0; i < PageSize; i++)
                    if (_slots[i].Visible) ApplyLedgerButtonState(_slots[i], _ids[i] == _selected);
            }
            _name.Text = view.Name;
            _map.Visible = _world.ProvinceMap is { } map && map.ProvincesOfState(view.Region).Length > 0;
            _status.Text = view.Status;
            _clock.Visible = view.DaysLeft >= 0;
            if (_clock.Visible)
                _clock.Text = Loc.Format(view.CanAnswer ? "regional_ui.reply" : "regional_ui.review", view.DaysLeft);
            _partner.Visible = view.Active || !string.IsNullOrWhiteSpace(view.Sponsor);
            if (_partner.Visible)
            {
                _stripe.Color = Color.FromString(view.SponsorColor ?? "", Ui.Colour("text.accent"));
                _sponsor.Text = string.IsNullOrWhiteSpace(view.Sponsor)
                    ? Loc.Get(view.Coalition ? "regional_ui.partner" : "regional_ui.movement") : view.Sponsor;
            }
            _indicators.Render(view);
            _detail.Text = view.Detail;
            _detail.Visible = !string.IsNullOrEmpty(view.Detail);
            _history.Text = view.History;
            _history.Visible = !string.IsNullOrWhiteSpace(view.History);
            var options = view.CanAnswer && _own
                ? RegionalPolitics.Options(_world, _country, _selected) : Array.Empty<RegionalResponseView>();
            UpdateOptions(options);
        }

        private void UpdateOptions(IReadOnlyList<RegionalResponseView> options)
        {
            _choices.Visible = options.Count > 0;
            if (options.Count != _responses.Count ||
                !_responses.Select(x => (x.Id, x.Region, x.OpenDay)).SequenceEqual(options.Select(x => (x.Id, _selected, x.OpenDay))))
            {
                ClearChildren(_choices);
                _responses.Clear();
                int region = _selected;
                for (int i = 0; i < options.Count; i++)
                {
                    var option = options[i];
                    var card = CareersCard(_choices);
                    var line = new HBoxContainer();
                    line.AddThemeConstantOverride("separation", 12);
                    card.AddChild(line);
                    var button = _game.CareersButton(line, "RegionalOption" + i, option.Name,
                        () => _game.RunCareersCommand(_world, _country, new RegionalResponseCommand
                        {
                            IssuerId = _country.Id, StateMapIndex = region, Choice = option.Id, OpenDay = option.OpenDay
                        }));
                    var detail = CareersText(line, "", "text.body_soft", 13);
                    detail.SizeFlagsStretchRatio = 2f;
                    detail.SizeFlagsVertical = SizeFlags.ShrinkCenter;
                    _responses.Add((option.Id, region, option.OpenDay, button, detail, CareersText(card, "", "state.warning", 13)));
                }
            }
            for (int i = 0; i < options.Count; i++)
            {
                var current = _responses[i];
                var option = options[i];
                current.Button.Text = option.Name;
                current.Detail.Text = option.Detail;
                current.Refusal.Text = option.Refusal;
                current.Button.Disabled = current.Refusal.Visible = !string.IsNullOrEmpty(option.Refusal);
            }
        }
    }
}
