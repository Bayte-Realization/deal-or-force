using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation.Shell;

public enum ShellMessagePreset
{
    Calm,
    Focus,
    Dispatch
}

public enum ShellMessageEvent
{
    WarDeclared,
    UltimatumReceived,
    DefconChanged,
    NuclearStrike,
    PeaceOffer,
    ArmyEncircled,
    BattleLost,
    WorldNews,
    ElectionSoon,
    ResearchFinished,
    CommodityShortage,
    ConstructionFinished
}

public sealed record ShellMessageDelivery(
    bool PauseClock,
    bool ShowNewspaperCard,
    bool AddAlertRow,
    bool WriteLog,
    bool Speed5SafetyPause);

/// <summary>
/// Presets and routing matrix for campaign message delivery:
/// Calm ("Спокойно", default), Focus (auto-pause discipline), and Dispatch (map feed).
/// </summary>
public static class ShellMessages
{
    public const string PresetSetting = "ui_shell_message_preset";

    // Actors on either side count. A border, alliance or common enemy does not make
    // a foreign treaty our treaty. Keep the chosen preset's safety stops visible.
    public static bool DirectlyInvolves(NewsFeed.Line line, Nation player) =>
        player is { IsHuman: true } && line is not null &&
        (line.ActorId == player.Id || line.TargetId == player.Id);

    public static ShellMessageDelivery ResolveHeadline(
        ShellMessagePreset preset, ShellMessageEvent evt, bool direct, bool observing,
        string headlineMode, int speed = 1)
    {
        var delivery = Resolve(preset, evt, direct, speed);
        if (!delivery.ShowNewspaperCard || delivery.PauseClock || delivery.Speed5SafetyPause) return delivery;
        var visible = headlineMode switch
        {
            "off" => false,
            "mine" => direct,
            "all" => true,
            _ => direct || observing || preset != ShellMessagePreset.Calm
        };
        return visible ? delivery : delivery with { ShowNewspaperCard = false };
    }

    public static ShellMessageEvent ClassifyNewsKind(string kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        "war" or "war_started" or "war_declared" or "invasion" => ShellMessageEvent.WarDeclared,
        "ultimatum" or "demand" => ShellMessageEvent.UltimatumReceived,
        "defcon" or "nuclear_alert" => ShellMessageEvent.DefconChanged,
        "nuclear" or "nuclear_strike" or "nuclear_retaliation" => ShellMessageEvent.NuclearStrike,
        "peace" or "peace_treaty" or "truce" => ShellMessageEvent.PeaceOffer,
        "encirclement" => ShellMessageEvent.ArmyEncircled,
        "battle_lost" or "defeat" => ShellMessageEvent.BattleLost,
        "election" => ShellMessageEvent.ElectionSoon,
        "research" or "technology" => ShellMessageEvent.ResearchFinished,
        "shortage" => ShellMessageEvent.CommodityShortage,
        "construction" or "construction_completed" => ShellMessageEvent.ConstructionFinished,
        _ => ShellMessageEvent.WorldNews
    };

    public static ShellMessagePreset ParsePreset(string value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "focus" or "paradox" => ShellMessagePreset.Focus,
        "dispatch" or "aoh" => ShellMessagePreset.Dispatch,
        _ => ShellMessagePreset.Calm
    };

    public static ShellMessageDelivery Resolve(
        ShellMessagePreset preset,
        ShellMessageEvent evt,
        bool involvesPlayer,
        int currentSpeed = 1)
    {
        var speed5 = currentSpeed >= 8;
        return preset switch
        {
            ShellMessagePreset.Focus => ResolveFocus(evt, involvesPlayer, speed5),
            ShellMessagePreset.Dispatch => ResolveDispatch(evt, involvesPlayer, speed5),
            _ => ResolveCalm(evt, involvesPlayer, speed5)
        };
    }

    private static ShellMessageDelivery ResolveCalm(ShellMessageEvent evt, bool involvesPlayer, bool speed5) => evt switch
    {
        ShellMessageEvent.NuclearStrike => new(true, true, true, true, true),
        ShellMessageEvent.UltimatumReceived when involvesPlayer => new(true, true, true, true, true),
        ShellMessageEvent.PeaceOffer when involvesPlayer => new(true, true, true, true, true),
        ShellMessageEvent.WarDeclared when involvesPlayer => new(true, true, true, true, true),
        ShellMessageEvent.WarDeclared => new(false, true, false, true, false),
        ShellMessageEvent.DefconChanged => new(speed5 && involvesPlayer, true, involvesPlayer, true, false),
        ShellMessageEvent.ArmyEncircled when involvesPlayer => new(speed5, true, true, true, speed5),
        ShellMessageEvent.BattleLost when involvesPlayer => new(false, false, true, true, false),
        ShellMessageEvent.WorldNews => new(false, true, false, true, false),
        ShellMessageEvent.ElectionSoon when involvesPlayer => new(false, false, true, true, false),
        ShellMessageEvent.ResearchFinished when involvesPlayer => new(false, false, true, true, false),
        ShellMessageEvent.CommodityShortage when involvesPlayer => new(false, false, true, true, false),
        ShellMessageEvent.ConstructionFinished when involvesPlayer => new(false, false, false, true, false),
        _ => new(false, false, false, true, false)
    };

    private static ShellMessageDelivery ResolveFocus(ShellMessageEvent evt, bool involvesPlayer, bool speed5) => evt switch
    {
        ShellMessageEvent.NuclearStrike => new(true, true, true, true, true),
        ShellMessageEvent.UltimatumReceived when involvesPlayer => new(true, true, true, true, true),
        ShellMessageEvent.PeaceOffer when involvesPlayer => new(true, true, true, true, true),
        ShellMessageEvent.WarDeclared => new(true, true, involvesPlayer, true, true),
        ShellMessageEvent.DefconChanged => new(true, true, involvesPlayer, true, true),
        ShellMessageEvent.ArmyEncircled when involvesPlayer => new(true, true, true, true, true),
        ShellMessageEvent.BattleLost when involvesPlayer => new(speed5, true, true, true, speed5),
        ShellMessageEvent.WorldNews => new(false, true, false, true, false),
        ShellMessageEvent.ElectionSoon when involvesPlayer => new(false, true, true, true, false),
        ShellMessageEvent.ResearchFinished when involvesPlayer => new(true, false, true, true, false),
        ShellMessageEvent.CommodityShortage when involvesPlayer => new(false, false, true, true, false),
        ShellMessageEvent.ConstructionFinished when involvesPlayer => new(false, false, false, true, false),
        _ => new(false, false, false, true, false)
    };

    private static ShellMessageDelivery ResolveDispatch(ShellMessageEvent evt, bool involvesPlayer, bool speed5) => evt switch
    {
        ShellMessageEvent.NuclearStrike => new(true, true, true, true, true),
        ShellMessageEvent.UltimatumReceived when involvesPlayer => new(speed5, true, true, true, speed5),
        ShellMessageEvent.PeaceOffer when involvesPlayer => new(false, true, true, true, false),
        ShellMessageEvent.WarDeclared when involvesPlayer => new(speed5, true, true, true, speed5),
        ShellMessageEvent.WarDeclared => new(false, true, false, true, false),
        ShellMessageEvent.DefconChanged => new(false, true, false, true, false),
        ShellMessageEvent.ArmyEncircled when involvesPlayer => new(false, true, true, true, false),
        ShellMessageEvent.BattleLost when involvesPlayer => new(false, false, false, true, false),
        ShellMessageEvent.WorldNews => new(false, true, false, true, false),
        ShellMessageEvent.ElectionSoon when involvesPlayer => new(false, false, true, true, false),
        ShellMessageEvent.ResearchFinished when involvesPlayer => new(false, false, false, true, false),
        ShellMessageEvent.CommodityShortage when involvesPlayer => new(false, false, false, true, false),
        ShellMessageEvent.ConstructionFinished when involvesPlayer => new(false, false, false, true, false),
        _ => new(false, false, false, true, false)
    };

    public static IReadOnlyList<ShellMessageEvent> AllEvents => (ShellMessageEvent[])Enum.GetValues(typeof(ShellMessageEvent));
}
