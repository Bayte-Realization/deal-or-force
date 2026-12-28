// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;
using Godot;
using DraftWorld = DealOrForce.Simulation.ScenarioMapDraft;

namespace DealOrForce;

public partial class ScenarioMapEditor
{
    private sealed class SnapshotTradeSheet(DraftWorld.SavedTrade saved)
    {
        private readonly OptionButton _years = new()
        {
            Name = "SnapshotTradeYears", FitToLongestItem = false, CustomMinimumSize = new Vector2(130, 44),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        private readonly ImportSheet _first = new(saved.Terms.First, "1");
        private readonly ImportSheet _second = new(saved.Terms.Second, "2");

        internal void Build(TabContainer tabs, CheckBox trade, string first, string second, int width)
        {
            var page = new ScrollContainer { Name = "SnapshotTrade", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            tabs.AddChild(page);
            // Keep the existing JSON tab and its keyboard navigation in place.
            tabs.SetTabTitle(2, PairLabel("trade_tab"));
            var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            page.AddChild(body);
            var enabled = new CheckBox { Name = "SnapshotTradeEnabled", Text = PairLabel("trade"),
                CustomMinimumSize = new Vector2(0, 44) };
            body.AddChild(enabled);
            var note = Caption(PairLabel(trade.ButtonPressed ? "trade_remove" : "trade_enable"));
            body.AddChild(note);
            var conditions = new VBoxContainer();
            body.AddChild(conditions);
            void Show(bool on)
            {
                enabled.SetPressedNoSignal(on);
                trade.SetPressedNoSignal(on);
                note.Visible = !on;
                conditions.Visible = on;
            }
            enabled.Toggled += Show;
            trade.Toggled += Show;
            Show(trade.ButtonPressed);
            BuildDuration(conditions);
            conditions.AddChild(new HSeparator());
            conditions.AddChild(Caption(Loc.Format("scenario.pair.trade_step", Fmt.Percent(TradeTermsCatalog.Spec.CutStep))));
            var halves = new BoxContainer { Vertical = width < 664 };
            halves.AddThemeConstantOverride("separation", 14);
            conditions.AddChild(halves);
            _first.Build(halves, first, second);
            _second.Build(halves, second, first);
        }

        private void BuildDuration(Container body)
        {
            var line = new HBoxContainer();
            body.AddChild(line);
            line.AddChild(FieldCaption(PairLabel("trade_years")));
            line.AddChild(_years);
            foreach (var years in TradeTermsCatalog.Spec.Years.Append(saved.Terms.Years).Distinct().Order())
            {
                _years.AddItem(years == 0 ? PairLabel("trade_open") : years.ToString(Loc.Culture), years);
                if (years == saved.Terms.Years) _years.Select(_years.ItemCount - 1);
            }
            var period = Caption("");
            period.Name = "SnapshotTradePeriod";
            body.AddChild(period);
            void RefreshPeriod()
            {
                var end = saved.EndFor(_years.GetSelectedId());
                var deadline = end < 0 ? PairLabel("trade_open") :
                    end <= saved.Today ? PairLabel("trade_expired") : Loc.Format("scenario.pair.trade_remaining", end, end - saved.Today);
                period.Text = Loc.Format("scenario.pair.trade_clock", saved.SignedDay, saved.Today) + " " + deadline;
            }
            _years.ItemSelected += _ => RefreshPeriod();
            RefreshPeriod();
            if (saved.Supplier.Length > 0 && saved.SupplyShare > 0)
                body.AddChild(Caption(Loc.Format("scenario.pair.trade_supply", saved.Supplier,
                    GoodName(saved.SupplyGood), Fmt.Percent(saved.SupplyShare))));
        }

        internal DraftWorld.TradeEdit Changes()
        {
            var value = new DraftWorld.TradeEdit(_years.GetSelectedId(), _first.Read(), _second.Read());
            return value == saved.Terms ? null : value;
        }

        private static string GoodName(string id) =>
            CommodityCatalog.TryParse(id, out var good) ? Loc.Get(CommodityCatalog.Get(good).Name) : id;

        private sealed class ImportSheet(DraftWorld.ImportTerms initial, string suffix)
        {
            private readonly HashSet<string> _chosen = new(initial.Goods, StringComparer.OrdinalIgnoreCase);
            private readonly CheckBox _all = new() { Name = "SnapshotTradeAll" + suffix, Text = PairLabel("trade_all"),
                ButtonPressed = initial.Goods.Length == 0, CustomMinimumSize = new Vector2(0, 44) };
            private readonly LineEdit _cut = new() { Name = "SnapshotTradeCut" + suffix, Text = Fmt.Number(initial.Cut * 100, "0.####"),
                SelectAllOnFocus = true, CustomMinimumSize = new Vector2(0, 44), SizeFlagsHorizontal = SizeFlags.ExpandFill,
                VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.NumberDecimal };

            internal void Build(Container halves, string importer, string partner)
            {
                var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                halves.AddChild(box);
                var title = Caption(Loc.Format("scenario.pair.trade_imports", importer, partner));
                title.AddThemeColorOverride("font_color", Ui.Colour("text.accent"));
                box.AddChild(title);
                box.AddChild(Caption(PairLabel("trade_cut")));
                box.AddChild(_cut);
                box.AddChild(_all);
                var goods = new HFlowContainer { Name = "SnapshotTradeGoods" + suffix };
                box.AddChild(goods);
                void ToggleGoods(bool all)
                {
                    if (!all && goods.GetChildCount() == 0) FillGoods(goods);
                    goods.Visible = !all;
                }
                _all.Toggled += ToggleGoods;
                ToggleGoods(_all.ButtonPressed);
            }

            private void FillGoods(Container goods)
            {
                var ids = CommodityCatalog.All.Select(CommodityCatalog.IdOf)
                    .Union(initial.Goods.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
                foreach (var id in ids.OrderBy(GoodName, StringComparer.CurrentCultureIgnoreCase))
                {
                    var choice = new Button { Text = GoodName(id), ToggleMode = true, CustomMinimumSize = new Vector2(0, 44) };
                    choice.SetMeta("commodity", id);
                    choice.SetPressedNoSignal(_chosen.Contains(id));
                    choice.Toggled += on => { if (on) _chosen.Add(id); else _chosen.Remove(id); };
                    goods.AddChild(choice);
                }
            }

            internal DraftWorld.ImportTerms Read()
            {
                var cut = initial.Cut;
                if (_cut.Text != Fmt.Number(cut * 100, "0.####"))
                {
                    if (!float.TryParse(_cut.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture,
                        out var percent) || !float.IsFinite(percent) || percent is < 0 or > 100)
                        throw ScenarioSnapshotTerms.Invalid("scenario.pair.trade_cut");
                    cut = percent / 100;
                }
                if (!_all.ButtonPressed && _chosen.Count == 0)
                    throw new InvalidOperationException(PairLabel("trade_choose"));
                var unchanged = _all.ButtonPressed ? initial.Goods.Length == 0 : _chosen.SetEquals(initial.Goods);
                var goods = unchanged ? initial.Goods :
                    _all.ButtonPressed ? Array.Empty<string>() : _chosen.Order(StringComparer.Ordinal).ToArray();
                return new(cut, goods);
            }
        }
    }
}
