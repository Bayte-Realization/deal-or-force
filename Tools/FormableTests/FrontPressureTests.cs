using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class FrontPressureTests
{
    [TestSuite("--front-pressure-only", Order = 3158, Description = "Front pressure depends on sustained fighting and land control in separate wars.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 730);
        Check(ScenarioWorldCheck.AttachMap(c, out var error), "stock map attaches " + error);
        foreach (var tag in new[] { "SYR", "MMR" })
        {
            var leader = c.NationByTag(tag);
            var prior = tag == "SYR" ? "syrian_army_overstretched" : "junta_overstretched";
            Check(!ModifierSystem.Has(leader, prior) && !ModifierSystem.Has(leader, FrontPressure.Id), "no automatic opening penalty " + tag);
            Check(ModifierSystem.Grant(c, leader, prior, c.Defines.FactionSeasonedDays), "old data still resolves " + tag);
            var active = leader.Modifiers.Single(m => m.Id == prior);
            var faction = Factions.All.First(f => f.Parent == tag);
            var choice = faction.ParentModifier;
            try
            {
                faction.ParentModifier = prior;
                Check(!FrontPressure.RetiredOpening(c, leader, active), "explicit mod grant survives " + tag);
            }
            finally { faction.ParentModifier = choice; }
            ModifierSystem.Tick(c);
            Check(!ModifierSystem.Has(leader, prior), "stock old opening grant retires on the next review " + tag);
        }
        foreach (bool reversed in new[] { false, true }) SeparateFronts(reversed);
    }

    private static void SeparateFronts(bool reversed)
    {
        var (world, a, b) = TerritorialRecoveryTests.World();
        var leader = reversed ? b : a;
        var enemy = reversed ? a : b;
        var second = world.AddNation(new Nation { Tag = "CCC", Name = "C", MapIndex = 503, Population = 100000 });
        var p = Array.IndexOf(world.ProvinceController, (ushort)leader.MapIndex);
        var one = new StrategicWar { Id = 0, AttackerId = leader.Id, DefenderId = enemy.Id };
        var two = new StrategicWar { Id = 1, AttackerId = second.Id, DefenderId = leader.Id };
        one.AttackerFront.Add(p);
        var other = Array.IndexOf(world.ProvinceController, (ushort)leader.MapIndex, p + 1);
        Check(p > 0 && other > 0, "test has two separate sectors");
        two.DefenderFront.Add(other);
        world.Wars.Add(one);
        world.Wars.Add(two);
        world.MarkWarsChanged();
        bool Review()
        {
            FrontPressure.Review(world, world.Wars);
            return ModifierSystem.Has(leader, FrontPressure.Id);
        }
        SetDay(world, 27);
        one.FieldResults = new() { new(18, true, leader.Id, 180, 140) };
        two.FieldResults = new() { new(20, false, leader.Id, 200, 190) };
        Check(!Review(), "new conflicts have a grace period");
        SetDay(world, 28);
        two.AttackerId = enemy.Id;
        Check(!Review(), "multiple records against one enemy do not stack");
        two.AttackerId = second.Id;
        two.FieldResults.Clear();
        Check(!Review(), "a paper war is not a second active front");
        world.Battles.Add(new LandBattle { WarId = 1, AttackerLosses = 60, DefenderLosses = 80 });
        world.SetProvinceController(other, (ushort)enemy.MapIndex);
        Check(!Review(), "distant allies and lost land cannot supply a second front");
        world.SetProvinceController(other, (ushort)leader.MapIndex);
        Check(Review() && Review() && leader.Modifiers.Count(m => m.Id == FrontPressure.Id) == 1,
            "two sustained engagements grant one temporary condition");
        Check(!ModifierSystem.Has(enemy, FrontPressure.Id) && !ModifierSystem.Has(second, FrontPressure.Id),
            "countries with one war avoid the penalty");
        two.Ended = true;
        SetDay(world, 49);
        ModifierSystem.Tick(world);
        Check(!Review(), "the condition expires after the front closes");
        two.Ended = false;
        world.Battles.Clear();
        two.FieldResults.Add(new(48, false, leader.Id, 150, 100));
        SetDay(world, 54);
        Check(!Review(), "old fighting expires even if the border remains contested");
    }

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("front pressure: " + reason);
        Console.WriteLine("PASS front pressure: " + reason);
    }
}
