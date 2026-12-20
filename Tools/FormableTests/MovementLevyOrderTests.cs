using System;
using System.Linq;
using DealOrForce.Simulation;

static class MovementLevyOrderTests
{
    [TestSuite("--movement-levy-order-only", Order = 3599,
        Description = "Parallel administration uses MapIndex order for rounding and a cash-limited host")]
    public static void Run()
    {
        // With enough money the two addition orders differ by one float step.
        float low = 0.10f, high = 0.15f;
        float canonical = (low + low) + high;
        float reversed = (high + low) + low;
        if (canonical == reversed) throw new Exception("The levy rounding control lost sensitivity.");

        foreach (bool limited in new[] { false, true })
        foreach (int[] order in new[]
        {
            new[] { 10, 30, 90 }, new[] { 10, 90, 30 }, new[] { 30, 10, 90 },
            new[] { 30, 90, 10 }, new[] { 90, 10, 30 }, new[] { 90, 30, 10 }
        })
        {
            var c = new Campaign(7799, new Defines
            {
                MovementParallelMomentum = 0f, MovementParallelSupport = 0.60f, MovementParallelLevy = 0.5f
            });
            // Id 0 is due on day 0. The human seat excludes strike and march orders.
            var movement = new MovementState { Id = "levy_test", Landless = true, IncomeWeekly = 0.125f };
            var actor = c.AddNation(new Nation { Tag = "MOV", MapIndex = 1, Movement = movement }, player: true);
            var host = c.AddNation(new Nation { Tag = "HST", MapIndex = 2, Population = 100, Gdp = 2f });
            actor.Treasury = 0f;
            host.Treasury = limited ? 0.17f : 1f;
            // Deliberately reverse the state list too. The first eligible region is
            // exactly at the threshold. The largest region is below it.
            foreach (var (key, people) in new[] { (90, 15), (30, 10), (10, 10), (5, 65) })
                c.States.Add(new ScenarioState
                {
                    MapIndex = key, NationMapIndex = host.MapIndex, Population = people, Stability = 0.8f
                });
            c.InvalidateStateIndex();
            movement.Support.Add(5, 0.59f);
            foreach (int key in order) movement.Support.Add(key, key == 10 ? 0.60f : 0.85f);
            var original = movement.Support.ToArray();

            MovementPower.Tick(c);

            float take = limited ? low : canonical;
            float left = limited ? 0.17f - low : ((1f - low) - low) - high;
            var label = $"limited={limited}, order={string.Join(",", order)}";
            if (actor.Treasury != take || movement.IncomeWeekly != 0.125f + take || host.Treasury != left)
                throw new Exception($"Levy {label}: collected {actor.Treasury:R}, income {movement.IncomeWeekly:R}, host {host.Treasury:R}");
            foreach (var region in c.States)
            {
                bool charged = region.MapIndex == 10 || (!limited && region.MapIndex != 5);
                if (region.Stability != (charged ? 0.8f - 0.002f : 0.8f))
                    throw new Exception($"Levy {label}: wrong choice of region {region.MapIndex}");
            }
            if (!movement.Support.SequenceEqual(original))
                throw new Exception($"Levy {label}: the source support dictionary changed.");
        }
        Console.WriteLine("PASS movement levy: six orders, both funding levels, exact totals and charged regions");
    }
}
