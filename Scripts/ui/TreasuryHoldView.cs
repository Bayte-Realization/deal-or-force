// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>One open expense in the economy drawer, or one shared selector below the classic sliders.</summary>
internal sealed class TreasuryHoldView
{
    private readonly VBoxContainer _rows = new() { Visible = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Label _note = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Button _action = new() { CustomMinimumSize = new Vector2(0, 44),
        AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Func<Campaign> _authority;
    private readonly Action _refresh;
    private readonly OptionButton _picker;
    private readonly List<BudgetLine> _lines;
    private readonly BudgetLine _fixed;
    private Campaign _world;
    private Nation _owner;
    private int _day, _until;
    private BudgetLine _line;

    internal TreasuryHoldView(VBoxContainer parent, BudgetLine line, Func<Campaign> authority, Action refresh)
    {
        _fixed = line;
        _authority = authority;
        _refresh = refresh;
        var suffix = line?.Id ?? "selected";
        _rows.Name = "TreasuryHold_" + suffix;
        _action.Name = "TreasuryHoldAction_" + suffix;
        _note.Name = "TreasuryHoldStatus_" + suffix;
        parent.AddChild(_rows);
        if (line is null)
        {
            _lines = BudgetCore.FiscalLines.Where(TreasuryInstructions.Supports).ToList();
            _picker = new OptionButton { Name = "TreasuryHoldLine", FitToLongestItem = false,
                CustomMinimumSize = new Vector2(0, 44), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            foreach (var item in _lines) _picker.AddItem(Loc.Get(item.Name));
            _picker.ItemSelected += _ => _refresh();
            _rows.AddChild(_picker);
        }
        _note.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        _action.AddThemeFontSizeOverride("font_size", Ui.Text(13));
        _action.Pressed += Send;
        ButtonFocusPresentation.Style(_action, false);
        _rows.AddChild(_note);
        _rows.AddChild(_action);
    }

    internal void Hide() => _rows.Visible = false;

    private BudgetLine Selected(Campaign world, Nation owner)
    {
        if (_fixed is not null) return _fixed;
        for (var i = 0; i < _lines.Count; i++)
        {
            var text = Title(world, owner, _lines[i]);
            if (_picker.GetItemText(i) != text) _picker.SetItemText(i, text);
        }
        return _picker.Selected < 0 ? null : _lines[_picker.Selected];
    }

    private static string Title(Campaign world, Nation owner, BudgetLine line)
    {
        var left = TreasuryInstructions.Remaining(world, owner, line.Id);
        var name = Loc.Get(line.NameFor(world));
        return left > 0 ? Loc.Format("treasury.hold.line", name, left) : name;
    }

    private bool Current(Campaign world, Nation owner) =>
        world is not null && owner is not null && ReferenceEquals(world, _authority()) && ReferenceEquals(world.Player, owner);

    internal void Refresh(Campaign world, Nation owner, bool atWar)
    {
        if (!Current(world, owner))
        {
            Hide();
            return;
        }
        _line = Selected(world, owner);
        _rows.Visible = TreasuryInstructions.Supports(_line);
        if (!_rows.Visible) return;
        _world = world;
        _owner = owner;
        _day = world.ElapsedDays;
        _until = TreasuryInstructions.Until(world, owner, _line.Id);
        _action.Disabled = !TreasuryInstructions.CanOrder(world, owner);
        _action.Text = _until > 0 ? Loc.Get("treasury.hold.release")
            : Loc.Format("treasury.hold.start", TreasuryInstructions.Days);
        _note.Text = Cost(owner, atWar) + "\n" + Explain(Delegation.Holds(owner, Delegation.Budget));
        _action.AccessibilityDescription = _note.Text;
    }

    private string Cost(Nation owner, bool atWar)
    {
        var rate = BudgetCore.RateOf(owner, _line);
        var weekly = BudgetCore.AmountAtRate(owner, _line, owner.Gdp / 52f, atWar, rate);
        var price = Loc.Format("treasury.hold.week", Rate(rate), Fmt.Money(weekly));
        if (_fixed is not null) price += "\n" + Loc.Get("treasury.hold.presets");
        return price;
    }

    private string Explain(bool delegated)
    {
        if (_action.Disabled) return Loc.Get("treasury.hold.disabled");
        if (_until > 0)
            return Loc.Format(delegated ? "treasury.hold.live" : "treasury.hold.prepared", _until - _day);
        return Loc.Get(delegated ? "treasury.hold.auto" : "treasury.hold.manual");
    }

    internal static string Rate(float value) => Loc.Format("fmt.percent", Fmt.Number(value * 100f, "0.##"));

    private void Send()
    {
        if (_action.Disabled || !_rows.IsVisibleInTree()) return;
        if (!Current(_world, _owner)) return;
        if (_until != TreasuryInstructions.Until(_world, _owner, _line.Id)) { _refresh(); return; }
        _world.Commands.Enqueue(new SetTreasuryHoldCommand
        {
            IssuerId = _owner.Id, LineId = _line.Id, ExpectedUntilDay = _until, RequestedDay = _day
        });
        _world.Commands.ApplyAll(_world);
        _refresh();
    }

    internal static string Summary(Campaign world, Nation owner)
    {
        if (owner?.TreasuryHolds is not { Count: > 0 } || !ReferenceEquals(world?.Player, owner)) return "";
        if (!world.IsHumanControlled(owner)) return "";
        var items = new List<string>();
        foreach (var line in BudgetCore.FiscalLines)
        {
            var left = TreasuryInstructions.Remaining(world, owner, line.Id);
            if (left > 0) items.Add(Loc.Format("treasury.hold.line", Loc.Get(line.NameFor(world)), left));
        }
        if (items.Count == 0) return "";
        var summary = Loc.Format("treasury.hold.summary", string.Join(" · ", items));
        return Delegation.Holds(owner, Delegation.Budget) ? summary + "\n" + Loc.Get("treasury.hold.stop") : summary;
    }
}
