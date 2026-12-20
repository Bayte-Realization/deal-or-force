using System;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class MilitiaRollTrial
{
    [SimBenchReport("--militia-roll", SimBenchPhase.PreCampaign, Order = 53,
        Description = "Headcount and losses of isolated militia and a regular control")]
    public static int Run(SimBenchContext ctx)
    {
        int failures = 0;
        void Check(bool ok, string detail)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + detail);
            if (!ok) failures++;
        }

        static (Army Unit, StrategicWar War, Campaign World) Pocket(string template, int size, int present, int days,
            int hours = 24)
        {
            var c = new Campaign(20240505) { StepOpensNewDay = false };
            c.Defines.HoursPerTick = hours;
            c.Nations.Add(new Nation { Id = 0, MapIndex = 1, Tag = "DEF" });
            c.Nations.Add(new Nation { Id = 1, MapIndex = 2, Tag = "ATK" });
            var war = new StrategicWar { Id = 1, DefenderId = 0, AttackerId = 1 };
            c.Wars.Add(war);
            var force = new Army
            {
                Id = 1, NationId = 0, AssignedWarId = 1, Divisions = 1, TemplateId = template,
                MaxPersonnel = size, Personnel = present, Strength = 1f, Organisation = 1f, SupplyLevel = 0.15f,
                CutOff = true, DaysCutOff = 18, PocketStores = 0
            };
            c.Armies.Add(force);
            for (int h = 0; h < 24 * days; h += hours) Attrition.Tick(c);
            return (force, war, c);
        }

        foreach (var size in new[] { 9000, 6200 })
        {
            var (force, war, c) = Pocket(MilitiaCore.TemplateId, size, size, 60);
            var floor = c.Defines.PocketHungerStrengthFloor;
            var expected = (int)MathF.Round(size * floor);
            Check(force.Strength == floor && force.Personnel == expected && c.Armies.Contains(force),
                $"militia {size} at {force.Strength:R} has {force.Personnel} / expected {expected}");
            Check(MathF.Abs(war.DefenderLosses - (size - expected)) < 0.01f,
                $"militia {size} ledger {war.DefenderLosses:R} / expected {size - expected}");
            var (hourly, hourlyWar, _) = Pocket(MilitiaCore.TemplateId, size, size, 60, hours: 1);
            Check(hourly.Strength == floor && hourly.Personnel == expected &&
                  MathF.Abs(hourlyWar.DefenderLosses - (size - expected)) < 0.01f,
                $"militia {size} under hourly accounting has {hourly.Personnel}, losses {hourlyWar.DefenderLosses:R}");
        }

        var (regular, regularWar, world) = Pocket("line_infantry", 12000, 12000, 1);
        var normal = (1f - regular.Strength) * regular.Divisions * MilitaryBootstrap.DivisionSize;
        Check(regular.Personnel == 12000 - (int)MathF.Round(normal) && normal > 0 && regularWar.DefenderLosses == normal,
            $"regular 12000 uses unchanged division rule {regular.Personnel}, losses {regularWar.DefenderLosses:R} / expected {normal:R}");

        var (last, lastWar, lastWorld) = Pocket(MilitiaCore.TemplateId, 9000, 2, 1);
        Check(last.Personnel == 0 && last.Strength == 0 && last.Power == 0 && !lastWorld.Armies.Contains(last) &&
              MathF.Abs(lastWar.DefenderLosses - 2f) < 0.01f,
            $"exhausted militia at {last.Personnel} men, strength {last.Strength:R}, lost {lastWar.DefenderLosses:R} / 2");
        var (zero, noLoss, emptyWorld) = Pocket(MilitiaCore.TemplateId, 9000, 0, 1);
        Check(zero.Strength == 0 && zero.Power == 0 && !emptyWorld.Armies.Contains(zero) && noLoss.DefenderLosses == 0,
            $"empty militia costs no more men in a starving pocket, lost {noLoss.DefenderLosses:R}");
        return failures == 0 ? 0 : 1;
    }
}
