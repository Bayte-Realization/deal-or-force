using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// A portfolio handed over is run (1 December 2026). A country given whole to its staff was run
/// beside the same country under the computer for two years, and whatever moved only in the second
/// was a lever nobody held: production methods, national projects, ambitions, laws and agendas,
/// networks, the taxes while there were still reserves.
/// </summary>
static class DelegationStaffTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("staff: " + label);
        Console.WriteLine("PASS staff: " + label);
    }

    private static string Source(params string[] parts)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "project.godot"))) root = Path.GetDirectoryName(root);
        return File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
    }

    public static void Run()
    {
        var computer = new Nation { Id = 1, Tag = "AI" };
        var player = new Nation { Id = 2, Tag = "PLY", IsHuman = true };
        foreach (var portfolio in Delegation.Portfolios)
            Check(Delegation.ComputerRuns(computer, portfolio), $"the computer runs {portfolio} for a country nobody plays");
        foreach (var portfolio in new[] { Delegation.Industry, Delegation.Intelligence, Delegation.Cabinet, Delegation.Command, Delegation.Navy, Delegation.Diplomacy, Delegation.Budget })
        {
            Check(!Delegation.ComputerRuns(player, portfolio), $"{portfolio} is the player's until it is handed over");
            Delegation.Set(player, portfolio, true);
            Check(Delegation.ComputerRuns(player, portfolio), $"{portfolio} handed over is run");
            Delegation.Set(player, portfolio, false);
            Check(!Delegation.ComputerRuns(player, portfolio), $"{portfolio} taken back is the player's again");
        }

        var panel = Source("Scripts", "ui", "StaffDelegationUI.cs");
        foreach (var portfolio in Delegation.Portfolios)
            Check(panel.Contains("(Delegation." + char.ToUpperInvariant(portfolio[0]) + portfolio[1..] + ",", StringComparison.Ordinal),
                $"the staff panel has a switch for {portfolio}");
        foreach (var (file, gate) in new[]
                 {
                     ("ProductionMethods.cs", "Delegation.Industry"), ("GrandProjects.cs", "Delegation.Industry"),
                     ("NationalAmbitions.cs", "Delegation.Cabinet"), ("PoliticalPolicies.cs", "Delegation.Cabinet"),
                     ("DomesticCrises.cs", "Delegation.Cabinet"), ("AddressToNation.cs", "Delegation.Cabinet"),
                     ("IntelNetworks.cs", "Delegation.Intelligence"), ("CovertOperations.cs", "Delegation.Intelligence"),
                     ("Shipbuilding.cs", "Delegation.Navy"), ("Generals.cs", "Delegation.Command"), ("SupportCore.cs", "Delegation.Command"),
                     ("WarDamage.cs", "Delegation.Construction"), ("InternationalOrganizations.cs", "Delegation.Diplomacy")
                 })
            Check(Source("Scripts", "Simulation", file).Contains("Delegation.ComputerRuns(", StringComparison.Ordinal) &&
                  Source("Scripts", "Simulation", file).Contains(gate, StringComparison.Ordinal),
                $"{file} asks who runs {gate["Delegation.".Length..].ToLowerInvariant()} instead of skipping every player");

        var plain = new PendingCampaignEvent { Options = new[] { new CampaignEventOption { Title = "Yes" }, new CampaignEventOption { Title = "No" } } };
        Check(EventSystem.IsCabinetBusiness(plain), "an ordinary event is the cabinet's business");
        foreach (var (option, what) in new[]
                 {
                     (new CampaignEventOption { DeclareWarOn = 7 }, "a war"), (new CampaignEventOption { DeclareWarOnTag = "RUS" }, "a war named by tag"),
                     (new CampaignEventOption { SeparatePeaceWarId = 3 }, "a peace"), (new CampaignEventOption { SecessionTargetId = 3 }, "a region leaving"),
                     (new CampaignEventOption { UnionFormableId = "union" }, "a union"), (new CampaignEventOption { RenouncesClaimOn = 4 }, "a claim given up")
                 })
            Check(!EventSystem.IsCabinetBusiness(new PendingCampaignEvent { Options = new[] { new CampaignEventOption(), option } }),
                $"{what} stays on the player's desk");

        var c = Campaign.CreateBootstrap(20261201);
        var n = c.NationByTag("DEU");
        c.ConfigureSinglePlayer(n.Id);
        n.Delegated.Clear();
        float Burden() => n.TaxRate + BudgetCore.RateOf(n, BudgetCore.Find("value_added_tax")) + BudgetCore.RateOf(n, BudgetCore.Find("corporate_tax"));
        var fiscal = AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor);
        Check(fiscal.WeeklyBalance < 0f, "the fixture starts with a deficit");
        // Two years of reserves: far from short, and not enough to carry the deficit for ever.
        n.Treasury = MathF.Max(fiscal.Reserve * 1.5f, -fiscal.WeeklyBalance * 110f);
        n.Stability = 0.8f;
        var before = Burden();
        Delegation.Tick(c, n);
        Check(MathF.Abs(Burden() - before) < 0.0001f, "a treasury nobody handed over keeps its rates");
        Delegation.Set(n, Delegation.Budget, true);
        Delegation.Set(n, Delegation.Construction, false);
        Delegation.Tick(c, n);
        Check(Burden() > before + 0.0001f, "a delegated treasury closes a lasting deficit while there are still reserves");
        n.Stability = 0.3f;
        var unsettled = Burden();
        Delegation.Tick(c, n);
        Check(Burden() <= unsettled + 0.0001f, "and does not raise taxes on an unsettled country that can still pay its way");
    }
}
