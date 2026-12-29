// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class CasualtyPersonnelTests
{
    [TestSuite("--casualty-personnel-only", IncludeInDefaultRun = false,
        Description = "A formation can expose at most the soldiers present, even at full combat strength.")]
    public static void Run()
    {
        var c = new Campaign(381);
        var battle = new LandBattle { Id = 81 };
        var rng = c.Random.State;
        var regular = Formation("line_infantry", 15_000);
        var small = Formation("line_infantry", 6_000);
        var militia = Formation("militia", 9_000);
        var full = Sample(regular);
        var shortLine = Sample(small);
        Check(full.Personnel == 15_000 && full.Casualties > 0, "a full formation supplies a nonzero reference");
        Check(shortLine.Personnel == 6_000, "a short formation exposes 6,000 soldiers");
        Check(MathF.Abs(shortLine.Casualties / full.Casualties - .4f) < 1e-5f,
            "the same exposure rate charges a smaller roster in proportion to its soldiers");
        Check(Sample(militia).Personnel == 9_000, "a full militia formation uses its own roster");

        small.Divisions = .4f;
        var fractional = Sample(small);
        Check(fractional.Personnel == shortLine.Personnel && MathF.Abs(fractional.Casualties - shortLine.Casualties) < .001f,
            "a smaller template expressed as a division fraction is not reduced twice");
        small.Divisions = 1f;
        small.Strength = .25f;
        Check(Sample(small).Personnel == 3_750, "a weaker formation still exposes only its effective strength");
        small.Strength = 1f;
        small.Personnel = 2_500;
        Check(Sample(small).Personnel == 2_500, "only those present are counted in an underfilled formation");
        small.Personnel = 0;
        Check(Sample(small) == (0f, 0f), "no losses or recovering personnel originate in an empty roster");

        var large = Formation("line_infantry", 30_000);
        large.Divisions = 2f;
        Check(Sample(large).Personnel == 30_000, "multiple divisions can still expose more than a standard roster");
        large.Personnel = 34_000;
        Check(Sample(large).Personnel == 30_000, "surplus soldiers are not counted as extra combat strength");
        Check(Sample(militia, 1_000_000f).Casualties == 9_000,
            "extreme modifiers cannot charge more casualties than soldiers available");
        Check(c.Random.State == rng, "sampling uses no random draw");
        Check(regular.Personnel == 15_000, "sampling leaves the reference formation intact");
        Check((militia.Personnel, militia.Strength, militia.Recovering) == (9_000, 1f, 0),
            "the casualty preview leaves militia strength and recovery intact");

        (float Personnel, float Casualties) Sample(Army army, float scale = 1f)
        {
            Warfare.FillBattleDamageRows(c, battle, new[] { army }, .2f, scale);
            return Warfare.BattleDamageRows(c, battle.Id)[0];
        }
    }

    private static Army Formation(string type, int people) => new()
    {
        TemplateId = type, Divisions = 1f, Strength = 1f, Personnel = people, MaxPersonnel = people
    };

    private static void Check(bool success, string note)
    {
        if (!success) throw new InvalidOperationException(note);
        Console.WriteLine("PASS casualty personnel · " + note);
    }
}
