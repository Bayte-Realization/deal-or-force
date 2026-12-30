// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private static readonly int[] YardSizes = { 1, 5, 15, 30 };
    private int _commissionSize = 5;
    private Label _yardRates, _yardPlan, _yardDue, _yardStores, _yardNotice, _yardNavy, _yardBalance;
    private ShipyardPlate _yardDrawing;
    private Button _yardPay;
    private OptionButton _yardHarbours;
    private int _yardPort = -1;
    private (int Owner, int Revision, int Language) _yardPorts;
    private readonly Dictionary<int, Button> _yardSizes = new();
    private VBoxContainer _yardQueue;
    private FleetQuote _yardOffer;
    private int _yardOwner = -1;
    private int _yardRowsHash;
    private string _yardMessage = "";

    private static Label YardLine(VBoxContainer rows, string id, bool heading = false)
    {
        var label = Title("", heading ? 15 : 13, Ui.Colour(heading ? "text.bright" : "text.body_soft"));
        label.Name = id;
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(label);
        return label;
    }

    private void BuildShipyard()
    {
        _yardSizes.Clear();
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", WarInsetStyle(12, 9));
        _recruitmentNavalHost.AddChild(panel);
        var rows = YardBook(panel);
        BuildPortSelector(rows);
        var bar = YardButtons(rows);
        foreach (var size in YardSizes)
        {
            var button = ActionButton("", () => SelectSquadronSize(size), 84, 38);
            button.Name = "ShipyardSize" + size;
            button.SetMeta("atlas_tab_button", true);
            _yardSizes.Add(size, button);
            bar.AddChild(button);
        }
        _yardPay = ActionButton("", SubmitSquadron, 166, 38, true);
        _yardPay.Name = "ShipyardCommission";
        bar.AddChild(_yardPay);
        _yardPlan = YardLine(rows, "ShipyardSummary", true);
        _yardDue = YardLine(rows, "ShipyardRemaining");
        _yardBalance = YardLine(rows, "ShipyardBalance");
        _yardStores = YardLine(rows, "ShipyardMaterials");
        _yardNotice = YardLine(rows, "ShipyardNotice");
        _yardNavy = YardLine(_recruitmentNavalHost, "ShipyardFleetTotals", true);
        _yardQueue = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _recruitmentNavalHost.AddChild(_yardQueue);
        _yardRowsHash = 0;
        _recruitmentFitDirty = true;
    }

    private VBoxContainer YardBook(PanelContainer panel)
    {
        var book = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        book.AddThemeConstantOverride("separation", 18);
        panel.AddChild(book);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 6);
        book.AddChild(rows);
        var plate = new ShipyardPlate
        {
            Name = "ShipyardProfile", MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = .42f,
            CustomMinimumSize = new Vector2(260, 138), ClipContents = true
        };
        book.AddChild(plate);
        _yardDrawing = plate;
        // Keep all the money and order controls above the fold at large text sizes.
        void Fit() => plate.Visible = book.Size.X >= 1080 * MathF.Max(1f, Ui.Text(13) / 13f);
        book.Resized += Fit;
        Fit();
        return rows;
    }

    private void BuildPortSelector(VBoxContainer rows)
    {
        var top = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        top.AddThemeConstantOverride("separation", 14);
        rows.AddChild(top);
        _yardRates = Title("", 14, Ui.Colour("shell.brass_hi"));
        _yardRates.Name = "ShipyardRates";
        _yardRates.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _yardRates.VerticalAlignment = VerticalAlignment.Center;
        _yardRates.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        top.AddChild(_yardRates);
        _yardHarbours = new OptionButton { Name = "ShipyardPort", FitToLongestItem = false, ClipText = true,
            CustomMinimumSize = new Vector2(220, 36), SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = .54f };
        top.AddChild(_yardHarbours);
        _yardHarbours.ItemSelected += index =>
        {
            _yardPort = _yardHarbours.GetItemId((int)index);
            _yardMessage = "";
            UpdateYardAfterClick();
        };
        _yardPorts = default;
    }

    private static HFlowContainer YardButtons(VBoxContainer box)
    {
        var row = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        row.AddThemeConstantOverride("h_separation", 6);
        row.AddThemeConstantOverride("v_separation", 4);
        box.AddChild(row);
        return row;
    }

    private void SelectSquadronSize(int hulls)
    {
        _commissionSize = hulls;
        _yardMessage = "";
        UpdateYardAfterClick();
    }

    // The release signal runs while the press guard still owns the button.
    // A paused game need not produce another tick to refresh the quote.
    private void UpdateYardAfterClick() => Callable.From(RefreshRecruitment).CallDeferred();

    private CommissionNewFleetCommand SquadronOrder(int owner) => new()
    {
        IssuerId = owner, ProvinceId = _yardPort, Hulls = _commissionSize, Mode = _recruitmentMode
    };

    private void SubmitSquadron()
    {
        var order = SquadronOrder(_yardOwner);
        var offer = _yardOffer;
        CommitImmediateCampaignWrite(c =>
        {
            if (c.Player?.Id != order.IssuerId || FleetQuote.For(c, c.Player, order) != offer)
            {
                _yardMessage = Loc.Get("yards.approval");
                return;
            }
            ImmediateCampaignCommands.Commit(c, order);
            _yardMessage = order.Refusal.Length > 0 ? order.Refusal : IsNetworkClient
                ? Loc.Get("yards.submitted") : Loc.Format("yards.done", offer.Ready, offer.Ordered);
        }, wakeGlobe: true);
        UpdateYardAfterClick();
    }

    private void RefreshRecruitmentNavalSection(Nation player)
    {
        if (_recruitmentNavalHost is null) return;
        if (!IsInstanceValid(_yardPay)) BuildShipyard();
        if (_yardHarbours.GetPopup().Visible || InterfaceInteractionGuard.PressIn(_recruitmentNavalHost)) return;
        if (_yardOwner != player.Id)
        {
            _yardMessage = "";
            _commissionSize = 5;
            _yardPort = -1;
            _yardOwner = player.Id;
        }
        RefreshHomePorts(player);
        _yardOffer = FleetQuote.For(_campaign, player, SquadronOrder(player.Id));
        ShowShipyardOffer(player, _yardOffer);
        var fleets = _campaign.Fleets.Where(f => f.NationId == player.Id && f.Hulls > 0).ToList();
        var daily = Shipbuilding.DailyCost(_campaign, player);
        _yardNavy.Text = Loc.Format("yards.current", fleets.Sum(f => f.Hulls), fleets.Sum(f => f.HullsOrdered), Fmt.Money(daily));
        RefreshYardQueues(fleets, player.Treasury < daily);
    }

    private void RefreshHomePorts(Nation player)
    {
        var revision = (player.Id, _campaign.MapRevision, Loc.Revision);
        if (revision == _yardPorts) return;
        _yardPorts = revision;
        var map = _campaign.ProvinceMap;
        var seen = new HashSet<int>();
        _yardHarbours.Clear();
        foreach (var port in FleetQuote.Harbours(_campaign, player))
        {
            if (seen.Add(map.ProvinceToState[port]))
                _yardHarbours.AddItem(Loc.Format("Home port: {0}.", ProvincePlace(port)), port);
        }
        _yardHarbours.AccessibilityName = Loc.Get("yards.harbour");
        _yardHarbours.Disabled = _yardHarbours.ItemCount == 0;
        if (_yardHarbours.Disabled)
        {
            _yardHarbours.AddItem(Loc.Get("yards.noport"));
            return;
        }
        var found = _yardHarbours.GetItemIndex(_yardPort);
        if (found < 0 && _yardPort > 0)
        {
            _yardHarbours.AddItem(Loc.Format("Home port: {0}.", ProvincePlace(_yardPort)), _yardPort);
            found = _yardHarbours.ItemCount - 1;
            _yardHarbours.SetItemDisabled(found, true);
        }
        _yardHarbours.Select(Math.Max(0, found));
        _yardPort = _yardHarbours.GetSelectedId();
    }

    private void ShowShipyardOffer(Nation player, FleetQuote quote)
    {
        var rate = quote.Rate;
        var phase = _campaign.Date.Year switch
        {
            < 1820 => "yards.sail", < 1880 => "yards.steam", < 1945 => "yards.steel", _ => "yards.modern"
        };
        _yardRates.Text = Loc.Get(phase) + "  ·  " + Loc.Format("yards.capacity",
            rate.Slipways.ToString("0.#", Loc.Culture), Fmt.Money(rate.UnitCost), rate.Days);
        _yardDrawing.Present(phase, quote);
        foreach (var (count, button) in _yardSizes)
        {
            button.Text = Loc.Get("yards.hulls") + " ×" + count;
            StyleButton(button, count == _commissionSize);
        }
        _yardPlan.Text = Loc.Format("yards.summary", quote.Ready, quote.Ordered, Fmt.Money(quote.Total));
        _yardDue.Text = quote.Ordered == 0 ? Loc.Format("yards.paid", Fmt.Money(quote.Advance)) :
            Loc.Format("yards.left", Fmt.Money(quote.Remaining), Fmt.Money(quote.DailyLimit()));
        DescribeStores(player, quote);
        PriceOrder(player, quote);
        ShowOrderBalance(player, quote);
    }

    private void ShowOrderBalance(Nation player, FleetQuote quote)
    {
        _yardBalance.Visible = !_yardPay.Disabled && quote.Ordered > 0;
        if (!_yardBalance.Visible) return;
        float shortfall = quote.Total - player.Treasury;
        _yardBalance.Text = shortfall > 0f ? Loc.Format("yards.balance",
            Fmt.Money(player.Treasury - quote.Advance), Fmt.ContractMoney(shortfall)) : Loc.Get("yards.deposit");
        _yardBalance.AddThemeColorOverride("font_color", Ui.Colour(shortfall > 0 ? "state.warning" : "state.positive"));
    }

    private void DescribeStores(Nation player, FleetQuote quote)
    {
        var bill = StrategicStockpiles.HullMaterialBill(_commissionSize, _recruitmentMode, _campaign);
        _yardStores.Text = Loc.Get("yards.stock") + "  ·  " + string.Join("  ·  ",
            bill.Select(pair => YardStock(player, pair)));
        if (quote.StabilityCost > 0) _yardStores.Text += "  ·  " + Loc.Format("yards.stability", Fmt.Percent(quote.StabilityCost));
    }

    private string YardStock(Nation player, KeyValuePair<string, float> line)
    {
        var have = StrategicStockpiles.Peek(_campaign, player, line.Key);
        var take = MathF.Min(have, line.Value);
        return RecruitmentDepotName(line.Key) + " " + take.ToString("0.##", Loc.Culture) + "/" +
            line.Value.ToString("0.##", Loc.Culture);
    }

    private void PriceOrder(Nation player, FleetQuote quote)
    {
        _yardPay.Text = Loc.Format("yards.start", Fmt.Money(quote.Advance));
        var reason = quote.Refusal(player);
        _yardPay.Disabled = reason.Length > 0;
        _yardPay.TooltipText = Ui.Tip(_yardPay.Disabled ? reason : Loc.Get("yards.stop"));
        if (quote.Harbour > 0 && quote.Shortfall(player) > 0)
            reason = Loc.Format("yards.short", Fmt.ContractMoney(quote.Shortfall(player)));
        _yardNotice.Text = _yardPay.Disabled ? reason : _yardMessage;
        _yardNotice.Visible = _yardNotice.Text.Length > 0;
        _yardNotice.AddThemeColorOverride("font_color", Ui.Colour(_yardPay.Disabled ? "state.warning" : "text.bright"));
    }

    private void RefreshYardQueues(List<Fleet> fleets, bool waiting)
    {
        var hash = new HashCode();
        hash.Add(Loc.Revision); hash.Add(_recruitmentMode); hash.Add(waiting); hash.Add(_yardOffer.Rate);
        foreach (var fleet in fleets)
        {
            hash.Add(fleet.Id); hash.Add(fleet.Name); hash.Add(fleet.Hulls); hash.Add(fleet.HullsOrdered);
            hash.Add(fleet.HullOrderMode); hash.Add(fleet.HullProgress);
            hash.Add(fleet.Strength); hash.Add(fleet.Supply); hash.Add(fleet.Readiness);
        }
        var state = hash.ToHashCode();
        if (state == _yardRowsHash) return;
        _yardRowsHash = state;
        ClearRuntimeChildren(_yardQueue);
        foreach (var fleet in fleets) AddFleetQueue(fleet, waiting);
        _recruitmentFitDirty = true;
    }

    private void AddFleetQueue(Fleet fleet, bool waiting)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", WarInsetStyle(12, 8));
        _yardQueue.AddChild(panel);
        var card = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddChild(card);
        var posture = Tr(fleet.HullOrderMode switch { MobilisationMode.RapidCallUp => "Rapid call-up",
            MobilisationMode.TotalMobilisation => "Emergency mobilisation", _ => "Standard training" });
        var label = YardLine(card, "FleetQueue" + fleet.Id, true);
        label.Text = Loc.Format("{0} · {1} hulls afloat · {2} on slipways ({3})",
            SquadronCaption(fleet), fleet.Hulls, fleet.HullsOrdered, posture);
        var status = YardLine(card, "FleetCondition" + fleet.Id);
        status.Text = Loc.Format("Strength {0:P0} · Supply {1:P0} · Readiness {2:P0}", fleet.Strength, fleet.Supply, fleet.Readiness);
        if (fleet.HullsOrdered > 0)
        {
            var next = Shipbuilding.DaysToNextHull(_campaign, fleet);
            status.Text += " · " + (waiting ? Loc.Get("yards.await") : next < 0
                ? Loc.Get("yards.idle") : Loc.Format("yards.next", next));
        }
        AddYardOrders(card, fleet);
    }

    private void AddYardOrders(VBoxContainer card, Fleet fleet)
    {
        var actions = YardButtons(card);
        foreach (var count in YardSizes)
        {
            var caption = count == 1 ? Loc.Get("yards.one") : Loc.Format("Order {0} hulls", count);
            var button = ActionButton(caption, () => ChangeHullOrder(fleet, count), 82, 34);
            button.Name = $"ShipyardAdd{fleet.Id}_{count}";
            actions.AddChild(button);
        }
        if (fleet.HullsOrdered > 0)
            actions.AddChild(ActionButton("Cancel", () => ChangeHullOrder(fleet, -fleet.HullsOrdered), 78, 34));
    }

    private void ChangeHullOrder(Fleet fleet, int count)
    {
        var order = new OrderHullsCommand { IssuerId = _yardOwner, FleetId = fleet.Id, Count = count, Mode = _recruitmentMode };
        CommitImmediateCampaignCommand(order, wakeGlobe: true);
        _yardMessage = IsNetworkClient ? Loc.Get("yards.submitted") : order.Refusal;
        UpdateYardAfterClick();
    }
}
