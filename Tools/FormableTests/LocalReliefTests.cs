using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class LocalReliefTests
{
    private const string Id = "emergency_local_relief";
    private const string Crews = "local_relief_crews";

    [TestSuite("--local-relief-only", Order = 3156, Description = "A bankrupt country can trade construction for emergency aid, once a year.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var (c, country, _) = TerritorialRecoveryTests.World();
        c.ConfigureSinglePlayer(country.Id);
        c.SetFeature("public_debt", true);
        var d = DecisionCatalog.Find(Id) ?? throw new Exception("Missing relief decision");
        var command = new TakeDecisionCommand { IssuerId = country.Id, DecisionId = Id };
        country.Treasury = -17;
        country.PoliticalPoints = 0;
        country.Stability = 0.101f;
        Check(Refused(c, country, d), "the option is closed above ten percent");
        command.Apply(c);
        Check(country.Stability == 0.101f && !country.DecisionAvailableDay.ContainsKey(Id), "an ineligible order is inert");
        country.Stability = 0.1f;
        Check(Available(c, country, d), "the threshold is inclusive");
        country.Stability = 0;
        Check(Available(c, country, d) && DecisionCatalog.Cost(country, d) == 0, "no cash, points or stability needed");
        Check(Refused(c, country, d with { MinimumCost = .01f }), "debt still blocks paid decisions");
        var building = NationalModifiers.Of(country, "construction_speed");
        var growth = NationalModifiers.Of(country, "stability_weekly");
        var previousDebt = country.PublicDebt;
        command.Apply(c);
        Check(country.Stability == .04f && country.Treasury == 0 && country.PublicDebt == previousDebt + 17 &&
            country.PoliticalPoints == 0, "4 points and the normal transfer of the overdraft to debt");
        Check(country.Modifiers.Single(m => m.Id == Crews).ExpiresDay == c.ElapsedDays + 90 &&
            Near(NationalModifiers.Of(country, "construction_speed"), building - .15f) &&
            Near(NationalModifiers.Of(country, "stability_weekly"), growth + .003f), "the tradeoff affects production and daily stability");
        command.Apply(c);
        Check(Refused(c, country, d) && country.Stability == .04f &&
            country.DecisionAvailableDay[Id] == c.ElapsedDays + 365, "the same order cannot be replayed");
        var roundTrip = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "relief"), "relief");
        Check(roundTrip.Success && ModifierSystem.Has(roundTrip.Campaign.Player, Crews) &&
            Refused(roundTrip.Campaign, roundTrip.Campaign.Player, d), "round trip retains both clocks");
        SetDay(c, 90);
        ModifierSystem.Tick(c);
        Check(!ModifierSystem.Has(country, Crews) && Refused(c, country, d), "crews return before the next review is available");
        SetDay(c, 365);
        country.Stability = 0;
        Check(Available(c, country, d), "a new crisis can be addressed one year later");

        var (world, ai, neighbour) = TerritorialRecoveryTests.World();
        world.SetFeature("public_debt", false);
        ai.Treasury = -1;
        ai.Stability = ai.PoliticalPoints = 0;
        AiStatecraft.RunTheCabinet(world, ai);
        Check(ai.Stability == .04f && ModifierSystem.Has(ai, Crews) && ai.Treasury == -1 &&
            !ModifierSystem.Has(neighbour, Crews), "AI cabinets receive the same option and costs");
    }

    private static bool Available(Campaign c, Nation n, DecisionDefinition d) =>
        DecisionCatalog.BlockReason(c, n, d).Length == 0 && !DecisionCatalog.IsBlocked(c, n, d);

    private static bool Refused(Campaign c, Nation n, DecisionDefinition d) =>
        DecisionCatalog.BlockReason(c, n, d).Length != 0 && DecisionCatalog.IsBlocked(c, n, d);

    private static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    private static bool Near(float x, float y) => MathF.Abs(x - y) < 1e-6f;

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("local relief: " + reason);
        Console.WriteLine("PASS local relief: " + reason);
    }
}
