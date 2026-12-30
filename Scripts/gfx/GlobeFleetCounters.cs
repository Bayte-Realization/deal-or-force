using System;
using DealOrForce.Presentation;
using Godot;

namespace DealOrForce;

/// <summary>
/// How big a fleet's counter is drawn. Kept beside the army counter's own constants in
/// spirit: the globe uses a bounded surface footprint; the flat map uses a continuous
/// detail scale shared with armies. Flat-map selection changes the frame, not its size.
/// </summary>
public sealed partial class GlobePresentation
{
    private HarborPeriod _fleetPeriod = HarborPeriod.Container;
    private Texture2D _sailPlate, _steamPlate;

    private static HarborPeriod FleetPeriodOf(Simulation.Campaign world) =>
        HarborArchitecture.Period(world.HistoricalEra?.Id, world.Date.Year);

    // Reuse every node, including its count and selection glow. Both replacement
    // images have the same size as the ones to which the current zoom was fitted.
    private void RefreshFleetPeriod(Simulation.Campaign world)
    {
        var period = FleetPeriodOf(world);
        if (period == _fleetPeriod) return;
        _fleetPeriod = period;
        if (_fleetNodes.Count == 0) return;
        var texture = FleetCounterArt();
        foreach (var parts in _fleetNodes.Values)
            if (IsInstanceValid(parts.Plate)) parts.Plate.Texture = texture;
    }

    private bool IsHistoricalFleetPlate(Texture2D plate) =>
        ReferenceEquals(plate, _sailPlate) || ReferenceEquals(plate, _steamPlate);

    private Texture2D FleetCounterArt()
    {
        var full = _fleetPeriod switch
        {
            HarborPeriod.Sail => _sailPlate ??= CreateFleetMarkerTexture(HarborPeriod.Sail),
            HarborPeriod.Steam => _steamPlate ??= CreateFleetMarkerTexture(HarborPeriod.Steam),
            _ => _fleetTexture
        };
        if (!_flatMap || !_flatStrategicCounters) return full;
        var deck = _fleetPeriod == HarborPeriod.Container
            ? new Rect2I(34, 61, 96, 26) : new Rect2I(35, 63, 90, 20);
        return CompactCounterTexture(full, deck);
    }

    private void SizeFleetCounter((Node3D Node, Label3D Count, Sprite3D Plate) parts)
    {
        var (node, count, plate) = parts;
        if (!IsInstanceValid(node) || !IsInstanceValid(count) || !IsInstanceValid(plate)) return;
        node.Scale = Vector3.One * (_flatMap ? _counterWorldPixel * _flatFleetScale : SurfaceCounterWidth(node, "fleet"));
        OrientSurfaceCounter(node, node.Position.Normalized());
        plate.Texture = FleetCounterArt();
        plate.FixedSize = count.FixedSize = false;
        plate.Billboard = count.Billboard = BaseMaterial3D.BillboardModeEnum.Disabled;
        plate.PixelSize = _flatMap
            ? Math.Clamp(Ui.Metric("map.flat_fleet_counter_width", 64f), 40f, 96f) / plate.Texture.GetWidth()
            : 1f / plate.Texture.GetWidth();
        count.PixelSize = plate.PixelSize * 1.45f;
        count.Position = Vector3.Zero;
        count.RenderPriority = 20;
        count.Width = 0f;
        count.Visible = true;
        if (plate.GetChildOrNull<Sprite3D>(0) is { } glow)
        {
            glow.FixedSize = plate.FixedSize;
            glow.PixelSize = plate.PixelSize;
            glow.Billboard = plate.Billboard;
            glow.Scale = _flatMap && _flatStrategicCounters
                ? new Vector3(plate.Texture.GetWidth() / 160f, plate.Texture.GetHeight() / 96f, 1f)
                : Vector3.One;
        }
    }

    /// <summary>The fleet plate at the far zoom; multiplied by the same counter scale armies use.</summary>
    private const float FleetPlatePixelSize = 0.00011f;

    /// <summary>
    /// The hull count on it, likewise - sized to read as a number on a card rather than a
    /// headline across it, in the clear middle the ship's silhouette leaves free.
    /// </summary>
    private const float FleetTextPixelSize = 0.00012f;

}
