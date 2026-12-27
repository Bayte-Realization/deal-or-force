// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

// Actual movement and combat stages on the four-province map. Both governments
// issue orders. No weekly supply, recruitment, diplomacy or peace terms here.
static partial class BattleDepthTests
{
    private static readonly int[] Trials = { 1, 555, 730, 20261226, 42, 123, 20240707, 20260830 };

    private static void FieldDay(Campaign c)
    {
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, c.ElapsedHours + 24);
        MilitaryOperations.Tick(c);
        Warfare.Tick(c);
    }

    private static void Commanders(Campaign c, int seat)
    {
        c.ConfigureSinglePlayer(seat);
        c.NationById(1 - seat).IsHuman = true;
        foreach (var u in c.Armies) u.DirectOrder = true;
    }

    private static void Prepare(Army u, bool plan = false)
    {
        u.Experience = .85f;
        u.Artillery = u.Recon = u.Engineers = .5f;
        if (plan) u.Planning = 1f;
    }

    private static void Hold(Campaign c, Army u, int province)
    {
        u.BattleId = u.AssignedWarId = u.OrderProvinceId = -1;
        u.OrderKind = ArmyOrder.Manual;
        u.PlanActive = false;
        u.ProvinceId = province;
        u.StateMapIndex = c.ProvinceMap.ProvinceToState[province];
    }

    private static int Attack(Campaign c, int seat)
    {
        int count = 0;
        foreach (var u in c.Armies)
        {
            if (u.NationId != seat || u.Personnel <= 0 || u.InBattle) continue;
            var order = new MoveArmyCommand { IssuerId = seat, ArmyId = u.Id, TargetProvinceId = 3 };
            order.Apply(c);
            if (order.Result == ArmyMoveResult.AttackIssued) count++;
        }
        return count;
    }

    private static int Take(Campaign c, int owner)
    {
        int days = 0;
        while (days < 120 && c.ProvinceController[3] != owner)
        {
            FieldDay(c);
            days++;
        }
        return c.ProvinceController[3] == owner ? days : 0;
    }

    // Battles may leave the bounded history. Look for actual contact each day,
    // including the four divisions originally kept in reserve behind the line.
    private static bool Keep(Campaign c, int owner, int response, out int reserves)
    {
        var orders = Attack(c, response);
        bool contact = false;
        reserves = 0;
        for (int day = 0; day < 35; day++)
        {
            FieldDay(c);
            if (c.ProvinceController[3] != owner || c.Wars[0].Ended) return false;
            contact |= c.Armies.Any(u => u.InBattle && u.NationId == response);
            reserves = Math.Max(reserves, c.Armies.Count(u => u.NationId == response && u.Id >= 17 && u.InBattle));
        }
        return orders == 14 && contact;
    }

    private static bool BreakThrough(int seed, float supply, bool trained)
    {
        var c = Fixture(seed, 7, 14);
        Commanders(c, 0);
        c.Battles.Clear();
        foreach (var u in c.Armies)
        {
            Hold(c, u, u.Id >= 17 ? 4 : u.ProvinceId);
            if (u.NationId == 0 && trained) Prepare(u, plan: true);
            if (u.NationId == 1) u.SupplyLevel = supply;
        }
        Check(Attack(c, 0) == 7, "the seven attacking divisions receive legal orders");
        var fall = Take(c, 500);
        int reserves = 0;
        var held = fall > 0 && Keep(c, 500, 1, out reserves) && reserves == 4;
        Console.WriteLine(FormattableString.Invariant(
            $"OUTNUMBERED seed={seed} supply={supply} trained={trained} capture={fall} reserves={reserves} held={held}"));
        return held;
    }

    private static (bool Fell, bool Retaken) Recover(int seed, int wait)
    {
        var c = Fixture(seed, 14, 7, .60f);
        Commanders(c, 1);
        var battle = c.Battles.Single();
        foreach (var u in c.Armies)
        {
            if (u.NationId == 0) { u.Experience = .2f; continue; }
            // Prior losses are an opening condition. Losses in the first
            // engagement and the fall of half the territory must occur in play.
            u.Personnel = 9_000;
            u.Strength = .6f;
            Prepare(u);
            if (u.Id < 16) continue;
            battle.Defenders.Remove(u.Id);
            Hold(c, u, 4);
        }
        while (!battle.Ended && c.ElapsedDays < 180) FieldDay(c);
        if (!battle.Ended || battle.WinnerId != 0 || c.ProvinceController[3] != 500) return default;
        Check(c.ProvinceController[4] == 501 && battle.DefenderLosses > 0, "the defenders lost ground and people");
        var fall = c.ElapsedDays;
        for (int i = 0; i < wait; i++) FieldDay(c);
        var force = c.Armies.Where(u => u.NationId == 1).Sum(u => u.Personnel);
        Check(force <= 63_000 && Attack(c, 1) == 7, "an understrength force may counterattack on its own orders");
        var days = Take(c, 501);
        bool held = days > 0 && Keep(c, 501, 0, out _);
        Console.WriteLine($"COUNTERATTACK seed={seed} fall={fall} wait={wait} personnel={force} recapture={days} held={held}");
        return (true, held);
    }

    [TestSuite("--counterattack-only", Phase = ArmySuitePhase.PreCampaign)]
    static void CheckCounterattack()
    {
        int ready = 0, equal = 0, untrained = 0, fallen = 0, now = 0, later = 0, late = 0;
        foreach (var seed in Trials)
        {
            if (BreakThrough(seed, .35f, true)) ready++;
            if (BreakThrough(seed, 1f, true)) equal++;
            if (BreakThrough(seed, .35f, false)) untrained++;
            var a = Recover(seed, 0);
            var b = Recover(seed, 5);
            var d = Recover(seed, 14);
            Check(a.Fell == b.Fell && a.Fell == d.Fell, "identical battles before the timing choice");
            if (a.Fell) fallen++;
            if (a.Retaken) now++;
            if (b.Retaken) later++;
            if (d.Retaken) late++;
        }
        Check(ready > equal && ready > untrained && ready < Trials.Length,
            "supply and preparation can overturn a 2:1 deficit without guaranteeing success");
        Check(now > late && now > 0 && now < fallen, "a prompt counterattack has a real but uncertain window");
        Console.WriteLine($"PASS advances held 35 days under all four reserves: prepared={ready} full-supply opponents={equal} ordinary={untrained} trials={Trials.Length}");
        Console.WriteLine($"PASS territory lost={fallen} regained and held under a reply: immediate={now} after-five={later} after-fourteen={late}");
    }
}
