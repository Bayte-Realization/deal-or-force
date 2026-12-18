using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class PlacementQueueMarkTests
{
    private const string Workshop = "fixture_workshop";

    [TestSuite("--placement-marks-only", Order = 3271, IncludeInDefaultRun = false,
        Description = "2024 regional marks, active and stalled work, batched training and seat privacy.")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 42);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "2024 map");
            var germany = c.NationByTag("DEU");
            var france = c.NationByTag("FRA");
            c.ConfigureSinglePlayer(germany.Id);
            c.AddHumanSeat(france.Id);
            foreach (var n in new[] { germany, france })
            {
                n.Treasury = 1_000_000;
                n.ManpowerReserve = 1_000_000;
            }
            int[] Land(Nation n) => c.StatesOf(n).Where(s => s.Population > 0 && !LakeRegions.IsWaterState(s)
                && RecruitmentSystem.DeploymentProvince(c, n.Id, s.MapIndex) > 0)
                .Select(s => s.MapIndex).OrderBy(i => i).Take(2).ToArray();
            var de = Land(germany);
            var fr = Land(france);
            Check(de.Length == 2 && fr.Length > 0, "valid issuing regions");
            Check(PlacementQueueMark.Snapshot(c, false).Length == 0 &&
                  PlacementQueueMark.Snapshot(c, true).Length == 0, "empty queues");
            Sites(c, germany, france, de, fr[0]);
            Training(c, germany, france, de, fr[0]);
            c.ObserverMode = true;
            Check(PlacementQueueMark.Snapshot(c, false).Length == 0 &&
                  PlacementQueueMark.Snapshot(c, true).Length == 0, "observer cannot read a seat");
            c.ObserverMode = false;
            c.ViewAs(france.Id);
            Check(PlacementQueueMark.Snapshot(c, false).Length == 0 &&
                  PlacementQueueMark.Snapshot(c, true).Length == 0, "looking at another seat grants no authority");
            c.TakeSeat(1);
            Check(PlacementQueueMark.Snapshot(c, false).Single().StateMapIndex == fr[0] &&
                  PlacementQueueMark.Snapshot(c, true).Single().StateMapIndex == fr[0], "hot seat shows only its own orders");
        }
        finally
        {
            BuildingCatalog.Remove(Workshop);
            BuildingCatalog.ResetCatalog();
            ScenarioHistory.UseBase();
        }
    }

    private static void Sites(Campaign c, Nation n, Nation other, int[] home, int foreign)
    {
        c.Defines.ConstructionSitesInParallel = true;
        c.Defines.ConstructionSitesBase = 3;
        c.Defines.ConstructionSitesMax = 3;
        c.Defines.ConstructionBudgetShare = 0f;
        Check(BuildingCatalog.Declare(Workshop, "Workshop", .5f, 60, .01f, "Fixture"), "modded building");
        Check(BuildingCatalog.TryParse(Workshop, out var mod), "mod catalogue id");
        void Build(Nation issuer, int state, BuildingKind kind)
        {
            var old = c.Construction.Count;
            new QueueConstructionCommand { IssuerId = issuer.Id, StateMapIndex = state, Building = kind }.Apply(c);
            if (c.Construction.Count != old + 1) throw new InvalidOperationException("Rejected building " + kind);
        }
        Build(n, home[0], BuildingKind.Agriculture);
        Build(other, foreign, BuildingKind.Agriculture);
        Build(n, home[1], BuildingKind.Infrastructure);
        Build(n, home[0], mod);
        Build(n, home[0], mod);
        var before = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        var marks = PlacementQueueMark.Snapshot(c, false);
        Check(before == CampaignFingerprint.Of(c) && rng == c.Random.State, "read-only map snapshot");
        Check(marks.Length == 2 && marks[0].StateMapIndex == home[0] && marks[1].StateMapIndex == home[1],
            "two German regions, no French data");
        Check(marks.Sum(m => m.Active) == 3 && marks.Sum(m => m.Waiting) == 1 &&
              ConstructionQueue.Schedule(c, n).Count(e => e.Funded && e.StartDays == 0) == 3,
            "three open slots and one waiting on the first morning");
        Check(marks[0].Types.Count == 2 && marks[0].Types.Single(t => t.TypeId == Workshop) is
            { Active: 1, Waiting: 1, Total: 2 }, "different and repeated types share a mark");
        foreach (var mark in marks) CheckLand(c, mark);
        new CancelConstructionCommand { IssuerId = n.Id, ProjectId = c.Construction[0].Id }.Apply(c);
        Check(PlacementQueueMark.Snapshot(c, false).Sum(m => m.Waiting) == 0 && marks[0].Waiting == 1,
            "cancellation releases a slot without mutating the old snapshot");
        ConstructionSystem.Tick(c);
        var paid = PlacementQueueMark.Snapshot(c, false);
        Check(paid.All(m => m.Progress > 0 && m.Progress <= 1), "progress follows paid work");
        var cash = n.Treasury;
        n.Treasury = 0;
        ConstructionSystem.Tick(c);
        var stalled = PlacementQueueMark.Snapshot(c, false);
        Check(stalled.Sum(m => m.Active) == 0 && stalled.Sum(m => m.Waiting) == 3 &&
            stalled[0].Progress == paid[0].Progress, "treasury stop preserves progress");
        n.Treasury = cash;
    }

    private static void Training(Campaign c, Nation n, Nation other, int[] home, int foreign)
    {
        RecruitmentOrder Train(Nation issuer, int state, string type, int count)
        {
            var command = new RaiseArmyCommand
                { IssuerId = issuer.Id, StateMapIndex = state, TemplateId = type, Divisions = count };
            int old = c.Recruitment.Count;
            command.Apply(c);
            if (c.Recruitment.Count != old + 1)
                throw new InvalidOperationException($"Rejected training {type}: {command.FailureReason}");
            return c.Recruitment.Last();
        }
        const string infantry = "line_infantry";
        var first = Train(n, home[0], infantry, 3);
        Train(other, foreign, infantry, 1);
        string second = RecruitmentSystem.Templates(c).First(t => t.Id != infantry &&
            RecruitmentSystem.Validate(c, n.Id, home[0], t.Id, 1).Length == 0).Id;
        Train(n, home[0], second, 1);
        Train(n, home[1], infantry, 2);
        first.TrainedDays = first.DurationDays / 2;
        var marks = PlacementQueueMark.Snapshot(c, true);
        Check(marks.Length == 2 && marks.Sum(m => m.Active) == 6 && marks.Sum(m => m.Waiting) == 0,
            "six formations train in parallel across two regions");
        Check(marks[0].Types.Count == 2 && marks[0].Types.Single(t => t.TypeId == infantry).Active == 3 &&
            Math.Abs(marks[0].Progress - first.TrainedDays * .75f / first.DurationDays) < .00001f,
            "regional training progress is weighted by formations");
        foreach (var mark in marks)
        {
            CheckLand(c, mark);
            Check(mark.ProvinceId == RecruitmentSystem.DeploymentProvince(c, n.Id, mark.StateMapIndex),
                "training points to actual deployment");
        }
        foreach (int p in c.ProvinceMap.ProvincesOfState(home[0])) c.SetProvinceController(p, (ushort)other.MapIndex);
        marks = PlacementQueueMark.Snapshot(c, true);
        Check(marks[0] is { Active: 0, Waiting: 4 } && marks[1].Active == 2, "occupation pauses only affected orders");
        CheckLand(c, marks[0]);
        c.SetProvinceController(marks[0].ProvinceId, (ushort)n.MapIndex);
        Check(PlacementQueueMark.Snapshot(c, true)[0].Active == 4, "one controlled province restores training");
        new CancelRecruitmentCommand { IssuerId = n.Id, OrderId = first.Id }.Apply(c);
        Check(PlacementQueueMark.Snapshot(c, true)[0] is { Total: 1, Progress: 0 } && marks[0].Total == 4,
            "cancelling one batch removes all its formations");
    }

    private static void CheckLand(Campaign c, PlacementQueueMark mark)
    {
        var map = c.ProvinceMap;
        int x = (int)((mark.Longitude + 180f) * map.Width / 360f);
        int y = (int)((90f - mark.Latitude) * map.Height / 180f);
        int p = map.CellToProvince[y * map.Width + x];
        Check(p == mark.ProvinceId && p > 0 && !map.IsWater(p) && map.ProvinceToState[p] == mark.StateMapIndex,
            "geographic round trip for " + mark.StateMapIndex);
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Placement marks " + label);
        Console.WriteLine("PASS placement marks " + label);
    }
}
