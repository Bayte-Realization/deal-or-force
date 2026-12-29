using System;

namespace DealOrForce.Simulation;

/// <summary>Absolute display sizes. Only "inherit" follows the shared size used by battles.</summary>
public readonly record struct CounterSizes(float Shared)
{
    public float Army { get; init; } = Shared;
    public float Support { get; init; } = Shared;
    public float Fleet { get; init; } = Shared;
    public bool HasReduction => Math.Min(Army, Math.Min(Fleet, Support)) < 1f;

    public const string SharedId = "map_counter_size";
    public const string ArmyId = "map_army_counter_size";
    public const string SupportId = "map_support_counter_size";
    public const string FleetId = "map_fleet_counter_size";
    public const string Inherit = "inherit";

    public static bool IsSizeSetting(string id) => id is SharedId or ArmyId or SupportId or FleetId;

    public static CounterSizes Read(bool touch)
    {
        var common = SharedFactor(touch);
        return new CounterSizes(common)
        {
            Army = Factor(ArmyId, common),
            Support = Factor(SupportId, common),
            Fleet = Factor(FleetId, common)
        };
    }

    private static float SharedFactor(bool touch) => SettingsCatalog.Chosen(SharedId) switch
    {
        "1.0" => 1f, "1.2" => 1.2f, "1.4" => 1.4f, "1.6" => 1.6f,
        _ => touch ? 1.2f : 1f
    };

    private static string Choice(string id)
    {
        var setting = SettingsCatalog.Of(id);
        if (setting is not { Kind: SettingKind.Choice }) return Inherit;
        if (!SettingsCatalog.Shown(setting) || SettingsSections.IsHidden(setting.Category)) return Inherit;
        return SettingsCatalog.Chosen(id);
    }

    private static float Factor(string id, float common) => Choice(id) switch
    {
        "0.85" => .85f, "1.0" => 1f, "1.25" => 1.25f, "1.5" => 1.5f,
        _ => common
    };

    // Only the reduced setting needs a guard. A distant symbol already under the
    // touch minimum keeps its normal width. Its clickable area stays on the plate.
    public static float TouchFactor(float factor, float physicalWidth) =>
        factor >= 1f ? factor : physicalWidth <= 36f ? 1f : Math.Max(factor, 36f / physicalWidth);
}
