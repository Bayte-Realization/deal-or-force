// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>Private information for the country actually at this war desk.</summary>
internal readonly record struct WarContinuation(int Owned, int Field, float Hidden, int Possible,
    float Support, bool CanReform, int AnswerDays)
{
    // A client can see the host's active hot seat in a synchronized campaign.
    // Its own assignment, including an unassigned seat, takes precedence.
    internal static int Viewer(Campaign world, StrategicWar war, bool observing, int? networkSeat)
    {
        if (observing || world?.Player is not { IsPlayer: true, IsHuman: true } player || world.ObserverMode ||
            war is not { Ended: false } || !war.Involves(player.Id) || world.Fallen.Contains(player.Id) ||
            !world.HumanSeats.Contains(player.Id) || networkSeat is int local && local != player.Id) return -1;
        return player.Id;
    }

    internal static bool Offered(Campaign world, StrategicWar war, int viewer) =>
        viewer >= 0 && PeaceOffers.AwaitingAnswer(war, viewer) && war.PendingOfferExpiresDay > world.ElapsedDays;

    // The ledger already visits the field armies to count commitments. Include
    // every live formation of this country, even one assigned to another front.
    internal static WarContinuation? Read(Campaign world, StrategicWar war, int? field,
        bool observing, int? networkSeat)
    {
        var viewer = Viewer(world, war, observing, networkSeat);
        if (viewer < 0 || world.ProvinceMap is not { } map || world.ProvinceController is not { } flags ||
            flags.Length <= map.ProvinceCount || map.ProvinceToNation.Length <= map.ProvinceCount) return null;
        var player = world.Player;
        if (player.MapIndex is <= 0 or > ushort.MaxValue) return null;
        var flag = (ushort)player.MapIndex;
        if (Land(world, flags, flag, firstOnly: true) != 0) return null;

        // FightsOnWithoutGround asks what would happen if the last title were
        // lost. It cannot tell us whether that has actually happened.
        var owned = Land(world, map.ProvinceToNation, flag, firstOnly: false);
        if (owned == 0 && !Factions.FightsOnWithoutGround(world, player)) return null;
        var possible = Partisans.DetachmentsInHiding(world, player);
        // A formation can disappear on the same day as the final province.
        // Only recount when the daily ledger's roster has actually changed.
        var active = field ?? Factions.Standing(world, player) - possible;
        return new(owned, active, Partisans.Hidden(player), possible, player.WarSupport,
            possible > 0 && player.Population > 0 && world.Defines.GuerrillaReformWeeklyChance > 0f,
            Offered(world, war, viewer) ? war.PendingOfferExpiresDay - world.ElapsedDays : 0);
    }

    // Use the live flag arrays. A supply trace may be absent or a day out of
    // date. IndexOf skips other flags in bulk, including split regions.
    private static int Land(Campaign world, ushort[] flags, ushort flag, bool firstOnly)
    {
        var map = world.ProvinceMap;
        int count = 0;
        for (int p = 1; p <= map.ProvinceCount; p++)
        {
            int skip = flags.AsSpan(p, map.ProvinceCount - p + 1).IndexOf(flag);
            if (skip < 0) break;
            p += skip;
            if (map.IsWater(p) || world.DestroyedProvinces.Contains(p)) continue;
            count++;
            if (firstOnly) break;
        }
        return count;
    }
}
