// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class ReleasedSubjectTests
{
    internal static Army[] Waiting(Campaign c, Nation first, Nation second)
    {
        var troops = c.Armies.Where(a => a.NationId == first.Id || a.NationId == second.Id).ToArray();
        Check(troops.Any(a => a.NationId == first.Id) && troops.Any(a => a.NationId == second.Id), "both countries");
        MilitaryAccess.Tick(c);
        Check(troops.All(a => a.ProvinceId == -1 && a.StateMapIndex == -1), "no post while occupied");
        return troops;
    }

    internal static void AfterPeace(Campaign c, Army[] waiting)
    {
        var owner = c.NationById(waiting[0].NationId);
        Exclusions(c, owner);
        var before = waiting.Select(Strength).ToArray();
        var roster = c.Armies.Count;
        var control = c.ProvinceController.ToArray();
        MilitaryAccess.Tick(c);
        foreach (var a in waiting)
        {
            var country = c.NationById(a.NationId);
            Check(a.ProvinceId == country.CapitalProvinceId && a.ProvinceId > 0, "back at a released capital");
            Check(c.ProvinceMap.ProvinceToNation[a.ProvinceId] == country.MapIndex, "owned ground");
            Check(a.StateMapIndex == c.ProvinceMap.ProvinceToState[a.ProvinceId], "posted to the correct region");
            Check((a.Latitude, a.Longitude) == c.ProvinceMap.CenterOf(a.ProvinceId), "unit anchor");
            Check(a.ReadyDay > c.ElapsedDays, "rest before action");
        }
        MilitaryAccess.Tick(c);
        Check(roster == c.Armies.Count && waiting.All(c.Armies.Contains), "same formations");
        Check(waiting.Select(Strength).SequenceEqual(before), "no recruits, recovery or supply gift");
        Check(control.SequenceEqual(c.ProvinceController), "no transfer of control");
        Console.WriteLine($"PASS released subjects {c.MapId} count={waiting.Length} men={waiting.Sum(a => a.Personnel)}");
    }

    private static (int, int, float, float, float, float) Strength(Army a) =>
        (a.Id, a.Personnel, a.Strength, a.Organisation, a.SupplyLevel, a.Equipment);

    private static Army Unit(Nation n) => new() { NationId = n.Id, Divisions = 1, Personnel = 500 };

    private static void Exclusions(Campaign c, Nation owner)
    {
        void Keep(Action<Army> setup)
        {
            var a = Unit(owner);
            setup(a);
            var position = (a.ProvinceId, a.StateMapIndex);
            StrategicDeploymentPlanner.DeployAfterOccupation(c, a);
            Check(position == (a.ProvinceId, a.StateMapIndex), "moved a formation not awaiting release");
        }
        Keep(a => a.ProvinceId = owner.CapitalProvinceId);
        Keep(a => a.StateMapIndex = owner.CapitalStateMapIndex);
        Keep(a => a.ProvinceId = -2);
        Keep(a => a.EmbarkedFleetId = 0);
        Keep(a => a.LentById = 0);
        Keep(a => a.BattleId = 0);
        Keep(a => a.Route.Add(owner.CapitalProvinceId));
        Keep(a => a.DirectOrder = true);
        Keep(a => a.NationId = c.NationByTag("SRB").Id);
        OnlyHome(c, owner);
    }

    private static void OnlyHome(Campaign c, Nation owner)
    {
        var home = c.ScenarioTerritories[owner.Tag];
        var p = home.First(x => x != owner.CapitalProvinceId);
        var subject = Unit(owner);
        subject.ProvinceId = 0;
        var who = (ushort)owner.MapIndex;
        c.ScenarioTerritories[owner.Tag] = new[] { p };
        try
        {
            c.SetProvinceController(p, (ushort)c.NationByTag("RUS").MapIndex);
            StrategicDeploymentPlanner.DeployAfterOccupation(c, subject);
            Check(subject.ProvinceId == 0, "other controlled land is outside the opening territory");
            c.SetProvinceController(p, who);
            c.ProvinceMap.ProvinceToNation[p] = (ushort)c.NationByTag("RUS").MapIndex;
            StrategicDeploymentPlanner.DeployAfterOccupation(c, subject);
            Check(subject.ProvinceId == 0, "control of a foreign province is insufficient");
            c.ProvinceMap.ProvinceToNation[p] = who;
            c.DestroyedProvinces.Add(p);
            StrategicDeploymentPlanner.DeployAfterOccupation(c, subject);
            Check(subject.ProvinceId == 0, "destroyed province");
            c.DestroyedProvinces.Remove(p);
            StrategicDeploymentPlanner.DeployAfterOccupation(c, subject);
            Check(subject.ProvinceId == p, "export marker and alternative home post");
        }
        finally
        {
            c.ProvinceMap.ProvinceToNation[p] = who;
            c.DestroyedProvinces.Remove(p);
            c.SetProvinceController(p, who);
            c.ScenarioTerritories[owner.Tag] = home;
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Released subjects: " + label);
    }
}
