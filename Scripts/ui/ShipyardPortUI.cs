// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private ShipyardPorts _yardDirectory;
    private YardLocationPicker _yardRegions, _yardHarbours;
    private bool _yardSelectionChanged;
    private bool YardPickerOpen => _yardRegions.Open || _yardHarbours.Open;

    private void BuildPortSelector(VBoxContainer rows)
    {
        var top = new BoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        top.AddThemeConstantOverride("separation", 6);
        rows.AddChild(top);
        _yardRates = Title("", 14, Ui.Colour("shell.brass_hi"));
        _yardRates.Name = "ShipyardRates";
        _yardRates.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _yardRates.VerticalAlignment = VerticalAlignment.Center;
        _yardRates.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        top.AddChild(_yardRates);

        var choices = new BoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.5f };
        choices.AddThemeConstantOverride("separation", 6);
        top.AddChild(choices);
        _yardRegions = new YardLocationPicker(this, choices, "ShipyardRegion", ChooseYardRegion);
        _yardHarbours = new YardLocationPicker(this, choices, "ShipyardPort", ChooseYardPort);
        _yardDirectory = null;
        void Fit()
        {
            float scale = MathF.Max(1f, Ui.Text(13) / 13f);
            top.Vertical = top.Size.X < 820 * scale;
            choices.Vertical = top.Size.X < 468 * scale;
        }
        top.Resized += Fit;
        Fit();
    }

    private void ChooseYardRegion(int region) => ChooseYardPort(_yardDirectory.FirstIn(region));

    private void ChooseYardPort(int port)
    {
        _yardPort = port;
        _yardSelectionChanged = true;
        _yardMessage = "";
        UpdateYardAfterClick();
    }

    private void RefreshHomePorts(Nation player)
    {
        if (_yardDirectory == null || !_yardDirectory.Reusable(_campaign, player))
            _yardDirectory = new ShipyardPorts(_campaign, player);
        else if (!_yardSelectionChanged) return;

        _yardSelectionChanged = false;
        int valid = _yardDirectory.Resolve(_yardPort);
        if (_yardPort > 0 && valid != _yardPort) _yardMessage = Loc.Get("yards.approval");
        _yardPort = valid;
        if (_yardPort < 0)
        {
            _yardRegions.Hide();
            _yardHarbours.Unavailable();
            return;
        }
        _yardRegions.Show(_yardDirectory.Regions(_yardPort), Loc.Get("Region"));
        _yardHarbours.Show(_yardDirectory.Ports(_yardPort), Loc.Get("yards.harbour"));
    }

    // Only genuine choices enter the OptionButton. Paging never changes the quoted order.
    private sealed class YardLocationPicker
    {
        private readonly HBoxContainer _row;
        private readonly OptionButton _choice;
        private readonly PopupMenu _popup;
        private readonly Button _previous, _next;
        private ShipyardPorts.Page _page;
        private string _role;

        public bool Open => _popup.Visible;

        public YardLocationPicker(DealOrForceGame game, BoxContainer parent, string name, Action<int> choose)
        {
            _row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _row.AddThemeConstantOverride("separation", 3);
            parent.AddChild(_row);
            _previous = game.ActionButton("‹", () => Turn(-1), 44, 44);
            _previous.Name = name + "Previous";
            _row.AddChild(_previous);
            _choice = new OptionButton { Name = name, FitToLongestItem = false, ClipText = true,
                CustomMinimumSize = new Vector2(108, 44), SizeFlagsHorizontal = SizeFlags.ExpandFill };
            _row.AddChild(_choice);
            _popup = _choice.GetPopup();
            _popup.AddThemeConstantOverride("v_separation", 24);
            _choice.ItemSelected += index => choose(_choice.GetItemId((int)index));
            _next = game.ActionButton("›", () => Turn(1), 44, 44);
            _next.Name = name + "Next";
            _row.AddChild(_next);
        }

        public void Hide() => _row.Hide();

        public void Unavailable()
        {
            _previous.Hide();
            _next.Hide();
            _choice.Clear();
            _choice.Disabled = true;
            _choice.AddItem(Loc.Get("yards.noport"));
            _choice.AccessibilityName = _choice.TooltipText = Loc.Get("yards.noport");
        }

        public void Show(ShipyardPorts.Page page, string role)
        {
            _page = page;
            _role = role;
            _row.Show();
            _choice.Clear();
            foreach (var item in page.Rows()) _choice.AddItem(item.Label, item.Id);
            _choice.Select(0);
            _choice.Disabled = false;
            _choice.AccessibilityName = _choice.TooltipText = role + " · " + _choice.GetItemText(0);
            _previous.Visible = _next.Visible = page.Last > 0;
            _previous.Disabled = page.Number == 0;
            _next.Disabled = page.Number == page.Last;
            _previous.AccessibilityName = _previous.TooltipText = role + " · " + Loc.Get("Previous page");
            _next.AccessibilityName = _next.TooltipText = role + " · " + Loc.Get("Next page");
        }

        private void Turn(int delta)
        {
            Show(_page.Turn(delta), _role);
            _choice.ShowPopup();
        }
    }
}
