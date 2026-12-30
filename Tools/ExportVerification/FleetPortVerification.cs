using System;
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Presentation;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task CheckFleetMap(DealOrForceGame game, Campaign world)
    {
        if (!OS.GetCmdlineUserArgs().Contains("--verify-yard-markers")) return;
        var flagship = world.Fleets.Where(f => f.NationId == world.Player.Id && f.Hulls > 0)
            .MaxBy(f => f.Hulls);
        if (flagship is null) throw new InvalidOperationException("The selected campaign needs a starting fleet.");
        var start = CampaignFingerprint.Of(world);
        var globe = game.VerificationGlobe;
        foreach (var (projection, distance) in new[] { ("sphere", 5.2f), ("flat", 4.7f), ("sector", 7.5f) })
        {
            game.VerificationContinuityView(projection != "sphere", flagship.Latitude, flagship.Longitude, distance);
            await Wait(.8);
            Check(globe.VerificationFleetPlate(world, flagship), "fleet count and period at the home station " + projection);
            await Capture("navy-" + world.ScenarioId + "-" + projection);
        }
        Check(CampaignFingerprint.Of(world) == start, "comparing squadron markings preserves the campaign");
    }

    private async Task<FleetQuote> ChooseDanzig(DealOrForceGame game, Campaign world, FleetQuote quote)
    {
        var city = CityCatalog.IndexOf("gdansk_pol");
        var port = CityCatalog.ProvincesOf(world.ProvinceMap)[city];
        var region = world.ProvinceMap.ProvinceToState[port];
        await SelectYardLocation(game, "ShipyardRegion", region);
        var label = await SelectYardLocation(game, "ShipyardPort", port);
        var name = CityCatalog.DisplayName(world, CityCatalog.All[city]);
        Check(label.StartsWith(name, StringComparison.Ordinal), "period port " + name + " is offered for the new fleet");
        GD.Print($"YARD_PORT city={name} province={port} region={region}");
        return quote with { Harbour = port };
    }

    private async Task<string> SelectYardLocation(DealOrForceGame game, string name, int id)
    {
        var choice = game.FindChild(name, true, false) as OptionButton ?? throw new InvalidOperationException(name);
        var at = choice.GetItemIndex(id);
        if (at < 0) throw new InvalidOperationException($"Missing {name} item {id}");
        Check(VisibleWithoutScroll(choice), name + " is visible");
        choice.Select(at);
        choice.EmitSignal(OptionButton.SignalName.ItemSelected, (long)at);
        await Wait(.25);
        Check(choice.GetSelectedId() == id, name + " stays selected after refresh");
        return choice.GetItemText(choice.Selected);
    }
}

public sealed partial class GlobePresentation
{
    private static HarborPeriod ExpectedCounter(Campaign c) => c.Date.Year switch
    {
        1619 => HarborPeriod.Sail,
        1854 => HarborPeriod.Steam,
        1986 or 2024 => HarborPeriod.Container,
        _ => FleetPeriodOf(c)
    };

    internal bool VerificationFleetPlate(Campaign c, Fleet fleet)
    {
        if (!_fleetNodes.TryGetValue(fleet.Id, out var parts)) return false;
        var plate = parts.Plate;
        GD.Print($"FLEET_ART year={c.Date.Year} stamp={_fleetPeriod} count={parts.Count.Text} visible={plate.IsVisibleInTree()} zoom={_flatZoom:0.00}");
        return ExpectedCounter(c) == _fleetPeriod && plate.IsVisibleInTree() && plate.Texture == FleetCounterArt()
            && parts.Count.Text.Contains(fleet.Hulls.ToString(), StringComparison.Ordinal);
    }
}
