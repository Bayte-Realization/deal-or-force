// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>Counts formations, just like RepatriateNow. AlreadyOutside is a subset of the total.</summary>
public readonly record struct MilitaryReturnPreview
{
    public bool KeepsPassage { get; init; }
    public int ReturnNow { get; init; }
    public int AwaitHome { get; init; }
    public int InBattle { get; init; }
    public int Battles { get; init; }
    public int AlreadyOutside { get; init; }
    public int Required => ReturnNow + AwaitHome + InBattle;

    private static string Units(int count) => Loc.Format(Plural.Key("access.leave.units", count), count);

    public string Describe()
    {
        if (Required == 0) return Loc.Get(KeepsPassage ? "access.leave.kept" : "access.leave.none");
        var line = AwaitHome > 0 ? Loc.Format("access.leave.wait", Units(AwaitHome))
            : Loc.Format("access.leave.now", Units(ReturnNow));
        if (InBattle > 0) line += "\n" + Loc.Format("access.leave.fighting", Units(InBattle), Battles);
        if (AlreadyOutside > 0) line += "\n" + Loc.Format("access.leave.already", Units(AlreadyOutside));
        return KeepsPassage ? Loc.Get("access.leave.kept") + "\n" + line : line;
    }
}

public static partial class MilitaryAccess
{
    // Allows logs rejected commands. Merely opening a panel must not log an order.
    internal static bool OrdersEnabled(Campaign c) => c is not null &&
        (!c.Defines.FeatureCommands.TryGetValue(nameof(MilitaryAccessCommand), out var feature) ||
            string.IsNullOrWhiteSpace(feature) || c.FeatureEnabled(feature));

    internal static bool KeepsPassage(Campaign c, int guest, int host) =>
        c?.NationById(host) is { } country && CanEnter(c, guest, (ushort)country.MapIndex, exceptHost: host);

    /// <summary>
    /// Read the guest's own formations before either party ends this direction of passage.
    /// No grant is toggled, even briefly. Set checks the whole guest, including stranded
    /// columns on other neutral ground, so report those separately inside the total.
    /// </summary>
    public static MilitaryReturnPreview PreviewRenunciation(Campaign c, int guest, int host)
    {
        if (!OrdersEnabled(c) || !Granted(c, guest, host)) return default;
        var own = c.NationById(guest);
        if (own is null || c.NationById(host) is null) return default;
        bool stays = KeepsPassage(c, guest, host);
        var shores = CancelledLandings(c, guest, host, stays);
        var counts = CountVisitors(c, guest, host, shores);
        int move = counts.Ready > 0 && HasSafeHome(c, own) ? counts.Ready : 0;
        return new MilitaryReturnPreview
        {
            KeepsPassage = stays, ReturnNow = move, AwaitHome = counts.Ready - move,
            InBattle = counts.Fighting, Battles = counts.Battles, AlreadyOutside = counts.Already
        };
    }

    private static (int Ready, int Fighting, int Battles, int Already) CountVisitors(
        Campaign c, int guest, int host, Dictionary<int, int> shores)
    {
        int ready = 0, fighting = 0, already = 0;
        HashSet<int> battles = null;
        foreach (var army in c.Armies)
        {
            if (army.NationId != guest) continue;
            var controller = ReturnHost(c, guest, GroundAfterRecall(army, shores), host);
            if (controller is null) continue;
            if (controller.Id != host && army.EmbarkedFleetId < 0) already++;
            if (army.InBattle && HasActiveBattle(c, army.BattleId))
            {
                (battles ??= new()).Add(army.BattleId);
                fighting++;
            }
            else ready++;
        }
        return (ready, fighting, battles?.Count ?? 0, already);
    }

    private static int GroundAfterRecall(Army army, Dictionary<int, int> shores) =>
        army.EmbarkedFleetId < 0 ? army.ProvinceId : shores?.GetValueOrDefault(army.Id) ?? 0;

    // Set first cancels illegal lifts. A peacetime ally can provide a port
    // without granting land passage. Passengers put ashore there count too.
    private static Dictionary<int, int> CancelledLandings(Campaign c, int guest, int host, bool stays)
    {
        if (c.SeaLifts.Count == 0 || c.ProvinceMap is null || c.ProvinceController is null) return null;
        Dictionary<int, int> arrivals = null;
        HashSet<ushort> allowed = null;
        for (var i = c.SeaLifts.Count - 1; i >= 0; i--)
        {
            var lift = c.SeaLifts[i];
            if (lift.NationId != guest || lift.Stage == 0) continue;
            allowed ??= LandingControllers(c, guest, host, stays);
            if (allowed.Contains(ControllerAt(c, lift.LandingProvinceId))) continue;
            var fleet = CargoFleet(c, lift.FleetId);
            if (fleet is null) continue;
            int shore = RecallShore(c, fleet);
            if (shore <= 0) continue;
            arrivals ??= new();
            foreach (int id in fleet.Carried) arrivals.TryAdd(id, shore);
        }
        return arrivals;
    }

    private static Fleet CargoFleet(Campaign c, int id)
    {
        foreach (var fleet in c.Fleets)
            if (fleet.Id == id) return fleet is { Hulls: > 0, Carried.Count: > 0 } ? fleet : null;
        return null;
    }

    // CancelOrder stops a moving fleet before PutAshore checks its berth.
    private static int RecallShore(Campaign c, Fleet fleet) =>
        fleet.Mission == FleetMission.Anchored && fleet.BerthProvinceId > 0
            ? fleet.BerthProvinceId : NavalInvasion.NearestFriendlyShore(c, fleet);

    private static HashSet<ushort> LandingControllers(Campaign c, int guest, int host, bool stays)
    {
        // SeaLift.Walkable also permits landings on either side of a live war.
        var allowed = Controllers(c, guest);
        if (!stays) allowed.Remove((ushort)c.NationById(host).MapIndex);
        foreach (var war in Warfare.LiveWars(c))
        {
            if (war.Ended || !war.Involves(guest)) continue;
            WarCoalition.FillControllers(c, war, true, allowed);
            WarCoalition.FillControllers(c, war, false, allowed);
        }
        return allowed;
    }

    // RepatriateOne can choose a component if and only if the home list is
    // nonempty. The preview needs one dry, controlled province, not its route.
    private static bool HasSafeHome(Campaign c, Nation own)
    {
        var map = c.ProvinceMap;
        var control = c.ProvinceController;
        var code = (ushort)own.MapIndex;
        if (own.MapIndex <= 0 || code == 0) return false;
        int last = Math.Min(map.ProvinceCount, control.Length - 1);
        int capital = own.CapitalProvinceId;
        if (ControllerAt(c, capital) == code && map.ProvinceToNation[capital] == code && !map.IsWater(capital)) return true;
        for (int p = 1; p <= last; p++)
        {
            p = Array.IndexOf(map.ProvinceToNation, code, p, last - p + 1);
            if (p < 0) break;
            if (control[p] == code && !map.IsWater(p)) return true;
        }
        return false;
    }
}
