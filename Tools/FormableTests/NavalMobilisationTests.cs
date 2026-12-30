// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using Mode = DealOrForce.Simulation.MobilisationMode;

internal static class NavalMobilisationTests
{
    [TestSuite("--naval-mobilisation-only", IncludeInDefaultRun = false,
        Description = "A rush order pays the same affordable stability cost from either naval panel.")]
    public static void Run()
    {
        foreach (var mode in new[] { Mode.RapidCallUp, Mode.TotalMobilisation })
        {
            NewSquadron(mode);
            Extend(mode);
            Waiting(mode);
        }
        FreeOfRush();
    }

    private static Campaign Coast()
    {
        var c = ExclaveSupplyTests.Rack();
        c.ConfigureSinglePlayer(0);
        c.Date = new GameDate(2024, 1, 1);
        c.Defines.AiNavalAmbition = 0;
        var n = c.Nations[0];
        n.Treasury = 100;
        foreach (var good in StrategicStockpiles.HullMaterialBill(1, Mode.Standard, c).Keys) n.Stockpiles[good] = 100;
        return c;
    }

    private static CommissionNewFleetCommand Request(Mode mode, int count) =>
        new() { IssuerId = 0, ProvinceId = 1, Hulls = count, Mode = mode };

    private static float Price(Mode mode, int count) =>
        count * (mode == Mode.RapidCallUp ? .0015f : .003f);

    private static void NewSquadron(Mode mode)
    {
        var c = Coast();
        var n = c.Nations[0];
        int count = mode == Mode.RapidCallUp ? 15 : 30;
        var order = Request(mode, count);
        float due = Price(mode, count);
        n.Stability = MathF.BitDecrement(due);
        var before = (n.Treasury, n.Stability, n.Stockpiles["Steel"], n.CharteredHulls);
        var quote = FleetQuote.For(c, n, order);
        order.Apply(c);
        Require(quote.StabilityCost == due && quote.Refusal(n) == order.Refusal, "same quote and refusal");
        Require(order.Refusal.Length > 0 && c.Fleets.Count == 0, "cannot spend more than current stability");
        Require(before == (n.Treasury, n.Stability, n.Stockpiles["Steel"], n.CharteredHulls), "no side effects");
        n.Stability = due;
        order.Apply(c);
        Require(order.Refusal == "" && n.Stability == 0 && c.Fleets.Count == 1, "can spend the exact balance");
    }

    private static void Extend(Mode mode)
    {
        var c = Coast();
        var n = c.Nations[0];
        Request(Mode.Standard, 1).Apply(c);
        var fleet = c.Fleets.Single();
        float due = Price(mode, 5);
        n.Stability = MathF.BitDecrement(due);
        var before = (n.Treasury, n.Stability, n.Stockpiles["Steel"]);
        Require(!Add(c, fleet, mode, 5), "old and new extension controls reject underfunding");
        Require(before == (n.Treasury, n.Stability, n.Stockpiles["Steel"]) && fleet.HullsOrdered == 0, "nothing taken");
        n.Stability = .5f;
        Require(Add(c, fleet, mode, 5) && n.Stability == .5f - due, "one full charge");
        float paid = n.Stability;
        Require(Add(c, fleet, mode, -1) && n.Stability == paid, "reduce without refund");
        Require(Add(c, fleet, Mode.Standard, -4) && n.Stability == paid, "cancel without refund");
    }

    private static bool Add(Campaign c, Fleet fleet, Mode mode, int count)
    {
        var command = new OrderHullsCommand { IssuerId = 0, FleetId = fleet.Id, Count = count, Mode = mode };
        command.Apply(c);
        return command.Refusal.Length == 0;
    }

    private static void Waiting(Mode mode)
    {
        var c = Coast();
        var n = c.Nations[0];
        Request(Mode.Standard, 1).Apply(c);
        Request(Mode.Standard, 1).Apply(c);
        var before = n.Stability;
        Request(mode, 1).Apply(c);
        var pending = c.Fleets.Single(f => f.Hulls == 0);
        Require(n.Stability == before - Price(mode, 1), "zero advance still pays for a rush");
        var copy = Copy(pending);
        c.Fleets[c.Fleets.IndexOf(pending)] = copy;
        Require(copy.Hulls == 0 && copy.HullsOrdered == 1 && copy.HullOrderMode == mode, "waiting state restored");
        var spent = (n.Treasury, n.Stability, n.Stockpiles["Steel"], n.CharteredHulls);
        for (int i = 0; i < 100; i++) Request(mode, 1).Apply(c);
        Require(c.Fleets.Count == 3 && spent == (n.Treasury, n.Stability, n.Stockpiles["Steel"], n.CharteredHulls),
            "repeated requests cannot create more unpaid squadrons");
        Require(Add(c, copy, mode, 1) && copy.HullsOrdered == 2, "extend the pending queue");
        Require(n.Stability == spent.Stability - Price(mode, 1), "extension charged once");
        Require(Add(c, copy, mode, -2) && c.Fleets.Count == 2, "cancel the whole pending queue");
    }

    private static Fleet Copy(Fleet f)
    {
        var options = new JsonSerializerOptions { IncludeFields = true };
        return JsonSerializer.Deserialize<Fleet>(JsonSerializer.Serialize(f, options), options);
    }

    private static void FreeOfRush()
    {
        var c = Coast();
        var n = c.Nations[0];
        n.Stability = 0;
        Request(Mode.Standard, 5).Apply(c);
        Require(Add(c, c.Fleets.Single(), Mode.Standard, 1) && n.Stability == 0, "ordinary order at zero stability");
        Request(Mode.TotalMobilisation, 2000).Apply(c);
        Require(c.Fleets.Count == 1, "no mass mobilisation at the stability floor");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new Exception("Shipbuilding stability: " + detail);
    }
}
