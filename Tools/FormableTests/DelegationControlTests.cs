using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class DelegationControlTests
{
    [TestSuite("--delegation-control-only", Order = 3174, IncludeInDefaultRun = false,
        Description = "Independent portfolios, repeated orders, saved authority and political mandates.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        var c = Scenario2024GoldenTests.MappedBootstrap(42);
        var n = c.NationByTag("POL");
        c.ConfigureSinglePlayer(n.Id);
        n.Delegated.Clear();
        void Change(string portfolio, bool on) =>
            new SetDelegationCommand { IssuerId = n.Id, Portfolio = portfolio, Delegated = on }.Apply(c);
        bool On(string name) => Delegation.Holds(n, name);
        var keys = Delegation.Portfolios;
        Check(keys.Count == keys.Distinct().Count(), "unique portfolio keys");
        Check(!On(Delegation.Construction), "new administration retains construction");
        Change(Delegation.Budget, true);
        Check(On(Delegation.Budget) && !On(Delegation.Construction), "tax authority does not include public works");
        Change(Delegation.Construction, true);
        Change(Delegation.Budget, false);
        Check(On(Delegation.Construction), "revoking taxes retains public works");
        n.Delegated.Clear();
        n.Delegated.Add(Delegation.Budget);
        Check(On(Delegation.Construction), "legacy budget marker keeps historic ownership");
        Change(Delegation.Budget, false);
        Check(!On(Delegation.Budget) && On(Delegation.Construction), "revoking a legacy treasury preserves effective construction");
        c.Defines.FeatureCommands[nameof(SetDelegationCommand)] = "politics";
        c.Defines.Features["politics"] = false;
        Check(!Delegation.MayChange(c), "blocked scenario is detected without an order");
        Change(Delegation.Budget, true);
        Check(!On(Delegation.Budget), "scenario refusal enforced");
        c.Defines.Features["politics"] = true;
        c.Defines.FeatureCommands.Remove(nameof(SetDelegationCommand));
        foreach (var key in keys) Change(key, false);
        foreach (var key in keys)
        {
            Change(key, true);
            Check(On(key) && keys.Count(On) == 1, key + " can be granted alone");
            Change(key, false);
            Check(!keys.Any(On), key + " can be reclaimed");
        }
        foreach (var key in keys) Change(key, true);
        var before = CampaignFingerprint.Of(c);
        foreach (var key in keys) Change(key, true);
        Change("unknown", true);
        Check(before == CampaignFingerprint.Of(c), "duplicate batch has no side effects");
        Check(keys.All(On), "whole cabinet granted");
        var restored = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(restored.Success && keys.All(key => Delegation.Holds(restored.Campaign.NationById(n.Id), key)), "permissions persist");
        foreach (var key in keys) Change(key, false);
        Check(!keys.Any(On), "all portfolios manually controlled");
        Change(Delegation.Cabinet, true);
        Check(Delegation.RunByAi(n) && !Delegation.RunByAi(n, Delegation.Command), "civil cabinet does not direct field orders");
        Change(Delegation.Cabinet, false);
        Change(Delegation.Command, true);
        Check(!Delegation.RunByAi(n) && Delegation.RunByAi(n, Delegation.Command), "command does not govern");
        Change(Delegation.Command, false);
        new StartPoliticalCareersCommand { IssuerId = n.Id }.Apply(c);
        PartyPolitics.RulingOf(n).Organisation = .8f;
        n.Inflation = .25f;
        n.PublicDebt = n.Gdp * .1f;
        PoliticalMandates.Review(c, n);
        Check(PoliticalCareers.Mandate(c, n) is null, "manual cabinet makes no pledge");
        Change(Delegation.Cabinet, true);
        PoliticalMandates.Review(c, n);
        var m = PoliticalCareers.Mandate(c, n);
        Check(m is { Active: true }, "delegated cabinet can commit");
        n.Cabinet.Clear();
        n.Stability = .85f;
        n.StandardOfLiving = .8f;
        n.Literacy = .9f;
        n.ShortageIndex = 0;
        n.Inflation = .01f;
        n.WeeklyBalance = .1f;
        n.PublicDebt = n.Gdp * .85f;
        var goal = m.Goal;
        var rng = c.Random.State;
        m.Goal = "debt";
        Check(CabinetSelection.Choose(c, n).Candidate.Id == "orthodox_treasurer",
            "a debt pledge favours the finance specialist");
        n.PublicDebt = 0;
        m.Goal = "jobs";
        Check(CabinetSelection.Choose(c, n).Candidate.Id == "industrial_mobiliser",
            "the same cabinet favours jobs under an employment mandate");
        n.Cabinet["economy"] = "industrial_mobiliser";
        n.Stability = .20f;
        Check(CabinetSelection.Choose(c, n).Office.Id == "interior" && rng == c.Random.State,
            "unrest changes the next vacancy without replacing an incumbent or drawing random numbers");
        m.Goal = goal;
        Change(Delegation.Cabinet, false);
        Check(m.Active, "taking control back preserves the current undertaking");
        m.Active = false;
        m.NextDay = 0;
        PoliticalMandates.Review(c, n);
        Check(!m.Active, "manual cabinet never renews automatically");
    }

    private static void Check(bool success, string description)
    {
        if (!success) throw new InvalidOperationException("Delegation: " + description);
        Console.WriteLine("PASS authority: " + description);
    }
}
