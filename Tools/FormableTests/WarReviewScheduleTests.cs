// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>A moving front cannot postpone another war's five-day review.</summary>
static class WarReviewScheduleTests
{
    static void Check(bool ok, string note)
    {
        if (!ok) throw new Exception("war review: " + note);
        Console.WriteLine("PASS war review: " + note);
    }

    public static void Run()
    {
        ConcurrentFronts(redrawBetweenSteps: false);
        ConcurrentFronts(redrawBetweenSteps: true);
    }

    static void ConcurrentFronts(bool redrawBetweenSteps)
    {
        var c = new Campaign(61112);
        var cells = Enumerable.Range(1, 8).Select(i => (ushort)i).ToArray();
        var owners = cells.Select(i => (ushort)(i + 10)).ToArray();
        for (int i = 0; i < cells.Length; i++)
        {
            var tag = "W" + i;
            c.Nations.Add(new Nation { Id = i, MapIndex = owners[i], Tag = tag, Name = tag, Population = 100_000, Gdp = 1 });
            c.States.Add(new ScenarioState { Id = tag, MapIndex = cells[i], NationId = tag,
                NationMapIndex = owners[i], Name = tag, Population = 100_000 });
        }
        var map = ProvinceTopology.Build(cells, owners, cells.Length, 1, _ => false);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap))!.SetValue(c, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController))!.SetValue(c, map.ProvinceToNation.ToArray());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation))!.SetValue(c, new float[map.ProvinceCount + 1]);

        StrategicWar War(int leader, int day) => new()
        {
            Id = leader + 1, AttackerId = leader, DefenderId = leader + 1,
            FrontDirty = false, LastFrontDay = day, AttackerWarSupport = .5f
        };
        var busy = War(0, 2);
        var first = War(2, 0);
        var second = War(4, 2);
        var twin = War(6, 0);
        var history = new StrategicWar { Id = 99, Ended = true, LastFrontDay = 1, WarScore = 77f };
        history.AttackerFront.Add(99);
        c.Wars.AddRange(new[] { busy, first, history, second, twin });
        var hours = typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!;
        var lost = Array.IndexOf(map.ProvinceToNation, owners[2]);
        var label = redrawBetweenSteps ? "with external redraws" : "with daily captures elsewhere";
        int busyChecks = 0, pairedChecks = 0, staggeredChecks = 0;
        for (int day = 3; day <= 13; day++)
        {
            hours.SetValue(c, day * 24L);
            float support = .6f + day * .01f;
            foreach (var n in c.Nations) n.WarSupport = support;
            // Another settlement can change control without marking this war dirty.
            if (day == 6) c.SetProvinceController(lost, owners[3]);
            busy.FrontDirty = true;
            if (redrawBetweenSteps) Warfare.RebuildFronts(c);
            Warfare.Tick(c);
            if (busy.AttackerWarSupport == support && busy.LastFrontDay == day) busyChecks++;
            if (twin.AttackerWarSupport == support && twin.LastFrontDay == day && first.LastFrontDay == day)
                pairedChecks += day is 5 or 10 ? 1 : -1;
            if (second.AttackerWarSupport == support && second.LastFrontDay == day)
                staggeredChecks += day is 7 or 12 ? 1 : -1;
        }
        Console.WriteLine($"Review {label}: busy={busyChecks}, paired={pairedChecks}, staggered={staggeredChecks}, score={first.WarScore}");
        Check(pairedChecks == 2 && staggeredChecks == 2, $"three quiet wars retain their own due dates {label}");
        Check(busyChecks == 11, $"the moving war is not delayed {label}");
        Check(first.AttackerOccupiedValue == 1f && first.Collapsed < 0 && first.WarScore == c.Defines.WarScoreMin,
            $"occupation changed without a fresh battle is reflected in the score {label}");
        Check(history.AttackerFront.Contains(99) && history.LastFrontDay == 1 && history.WarScore == 77,
            $"the historical war was not redrawn or scored {label}");
    }
}
