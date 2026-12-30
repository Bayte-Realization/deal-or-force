// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;

internal static class TreasuryHoldTests
{
    [TestSuite("--treasury-holds-only", IncludeInDefaultRun = false,
        Description = "Treasury rate holds, authority, expiry, relief, plan and persistence.")]
    public static void Run()
    {
        Authority();
        Expiry();
        Minister();
        Concessions();
        Persistence();
    }

    private static Campaign Fixture()
    {
        var world = ExclaveSupplyTests.Rack();
        world.ConfigureSinglePlayer(0);
        world.Player.Delegated.Clear();
        return world;
    }

    private static void Day(Campaign c, int target)
    {
        var date = c.Date;
        date.Advance((target - c.ElapsedDays) * 24);
        c.RestoreRuntimeState(date, target, true, c.Random.State, c.Player.Id, c.HumanSeats.ToArray(),
            0, c.NextBattleId, c.MapRevision, true, null, null, null, null);
    }

    private static SetTreasuryHoldCommand Order(Campaign world, string id, int expected = 0) => new()
    {
        IssuerId = world.Player.Id, LineId = id, ExpectedUntilDay = expected, RequestedDay = world.ElapsedDays
    };

    private static int Left(Campaign c, string id) => TreasuryInstructions.Remaining(c, c.Player, id);

    private static void Authority()
    {
        var c = Fixture();
        var original = CampaignFingerprint.Of(c);
        foreach (var id in new[] { "income_tax", "policing", InflationCore.PolicyLineId, "", "missing" })
            Order(c, id).Apply(c);
        Check(c.Player.TreasuryHolds is null && CampaignFingerprint.Of(c) == original, "unsupported entries have no effect");
        new SetTreasuryHoldCommand { IssuerId = 1, LineId = "education", RequestedDay = 0 }.Apply(c);
        Check(c.Nations[1].TreasuryHolds is null, "AI seat");
        var order = Order(c, "research");
        c.ObserverMode = true;
        order.Apply(c);
        c.ObserverMode = false;
        c.Defines.FeatureCommands[nameof(SetDelegationCommand)] = "custom_off";
        order.Apply(c);
        Check(c.Player.TreasuryHolds is null, "observer and disabled delegation");
        c.Defines.FeatureCommands.Remove(nameof(SetDelegationCommand));
        c.Commands.SubmitInterceptor = _ => true;
        c.Commands.Enqueue(order);
        c.Commands.ApplyAll(c);
        Check(Left(c, "research") == 0, "client waits for authority");
        c.Commands.SubmitInterceptor = null;
        Check(NetworkCommandCodec.TryEncode(order, out var type, out var data), "encode");
        Check(NetworkCommandCodec.TryDecode(type, data, out var decoded), "decode");
        decoded.Apply(c);
        Check(Left(c, "research") == 90 && CampaignFingerprint.Of(c) != original, "host order and fingerprint");
        var read = CampaignFingerprint.Of(c);
        Check(Left(c, "research") == 90 && CampaignFingerprint.Of(c) == read, "reading does not change the world");
    }

    private static void Expiry()
    {
        var c = Fixture();
        Order(c, "education").Apply(c);
        Day(c, 1);
        Order(c, "education").Apply(c);
        Check(Left(c, "education") == 89, "duplicates do not extend the term");
        var release = Order(c, "education", 90);
        release.Apply(c);
        Check(c.Player.TreasuryHolds is null, "release the last hold");
        Order(c, "education").Apply(c);
        release.Apply(c);
        Check(Left(c, "education") == 90, "stale cancellation cannot release a replacement");
        Day(c, 90);
        Check(Left(c, "education") == 1, "last protected day");
        Day(c, 91);
        Check(Left(c, "education") == 0, "exclusive expiry");
        var expired = CampaignFingerprint.Of(c);
        TreasuryInstructions.Prune(c, c.Player);
        Check(c.Player.TreasuryHolds is null && CampaignFingerprint.Of(c) == expired, "expired data adds no fingerprint bytes");
    }

    private static void Minister()
    {
        var c = Fixture();
        var n = c.Player;
        n.MilitarySpending = .20f;
        n.Treasury = n.Gdp * .6f;
        n.Stability = .8f;
        foreach (var line in BudgetCore.FiscalLines.Where(TreasuryInstructions.Supports))
            Order(c, line.Id).Apply(c);
        Check(n.TreasuryHolds.Count == 6, "six delegated expense lines");
        var rates = BudgetCore.FiscalLines.Where(TreasuryInstructions.Supports)
            .ToDictionary(line => line.Id, line => BudgetCore.RateOf(n, line));
        var build = Delegation.Holds(n, Delegation.Construction);
        new SetDelegationCommand { IssuerId = n.Id, Portfolio = Delegation.Budget, Delegated = true }.Apply(c);
        Check(n.TreasuryMonthDay == c.ElapsedDays, "minister ran on handover");
        Check(rates.All(item => BudgetCore.RateOf(n, BudgetCore.Find(item.Key)) == item.Value), "rates survive the first review");
        Check(QuickAmountRules.PlanBalanceToZero(c, n, false).Changes.All(change => !rates.ContainsKey(change.LineId)), "automatic balance");
        Day(c, 10);
        var road = BudgetCore.Find("infrastructure");
        new SetPolicyRateCommand { IssuerId = n.Id, LineId = road.Id, Value = .0375f }.Apply(c);
        n.Treasury = -1f;
        AiStatecraft.RunTheTreasury(c, n);
        Check(BudgetCore.RateOf(n, road) == .0375f && Left(c, road.Id) == 80, "manual edit keeps its deadline under pressure");
        Delegation.Set(n, Delegation.Budget, false);
        Delegation.Set(n, Delegation.Budget, true);
        Check(Left(c, road.Id) == 80, "temporary pause preserves the order");
        Order(c, "armed_forces", 90).Apply(c);
        AiStatecraft.RunTheTreasury(c, n);
        Check(n.MilitarySpending != .20f, "unlocked army responds again");
        new SetDelegationCommand { IssuerId = n.Id, Portfolio = Delegation.Budget, Delegated = false }.Apply(c);
        Check(n.TreasuryHolds is null && build == Delegation.Holds(n, Delegation.Construction), "explicit hand-back without changing construction");
    }

    private static void Concessions()
    {
        var c = Fixture();
        var n = c.Player;
        n.WelfareSpending = n.EducationSpending = .04f;
        Order(c, "education").Apply(c);
        Check(MassProtests.RestoreSpending(c, n, .08f, .02f), "remaining share restored");
        Check(n.EducationSpending == .04f && MathF.Abs(n.WelfareSpending - .05f) < .00001f, "no redirected money");
        Order(c, "welfare").Apply(c);
        Check(!MassProtests.RestoreSpending(c, n, .09f, .02f), "no false concession");
    }

    private static Campaign Reload(Campaign c)
    {
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        return SaveSystem.ReadBinary(buffer).Restore();
    }

    private static void Persistence()
    {
        var c = Fixture();
        Check(Reload(c).Player.TreasuryHolds is null, "absent optional data");
        Order(c, "research").Apply(c);
        Day(c, 12);
        Order(c, "education").Apply(c);
        var loaded = Reload(c);
        Check(Left(loaded, "research") == 78 && Left(loaded, "education") == 90, "independent deadlines survive save");
        var expected = CampaignFingerprint.Of(loaded);
        loaded.Player.TreasuryHolds = loaded.Player.TreasuryHolds.Reverse().ToDictionary(item => item.Key, item => item.Value);
        Check(CampaignFingerprint.Of(loaded) == expected, "dictionary insertion order is irrelevant");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Treasury holds: " + detail);
        Console.WriteLine("PASS treasury holds: " + detail);
    }
}
