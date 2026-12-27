// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>K02–K04. Compare the observed national order and gross production
/// with a breakdown from the actual staffed units before trade and storage.</summary>
internal sealed class FuelBreakdown : IDisposable
{
    private readonly Campaign _world;
    private readonly ProductionChains.FuelInspection _source;
    private readonly StreamWriter _nations, _regions;
    private int _samples, _sites;
    private double _maxDemand, _maxOutput;

    internal FuelBreakdown(Campaign world, Commodity fuel, Func<string, string, StreamWriter> open)
    {
        _world = world;
        _source = new ProductionChains.FuelInspection(world, fuel);
        _nations = open("production",
            "day,id,method,plants,households,method_extra,order,primary,secondary,gross,full_uranium,full_energy,prior_uranium,prior_energy,prior_chemicals,prior_fuel,price_factor,uranium_bill,energy_bill,chemicals_bill");
        _regions = open("primary", "day,id,region,deposit,actual,with_uranium,with_energy");
        world.FuelInspection = _source;
    }

    internal void Record(Nation nation, MarketQuote quote)
    {
        int day = _world.ElapsedDays;
        var r = _source.Read(nation, day);
        if (r == null)
        {
            if (quote.Demand != 0f || quote.Made != 0f)
                throw new InvalidDataException($"Missing fuel inputs on day {day} for {nation.Tag}.");
            return;
        }

        double demand = r.Plants + r.People + r.Methods;
        double made = r.Made + r.Recovered;
        _maxDemand = Math.Max(_maxDemand, Check(nation, "demand", demand, r.Order, day));
        _maxOutput = Math.Max(_maxOutput, Check(nation, "output", made, r.Output, day));
        _nations.WriteLine(FormattableString.Invariant(
            $"{day},{nation.Id},{r.Method},{r.Plants:R},{r.People:R},{r.Methods:R},{r.Order:R},{r.Made:R},{r.Recovered:R},{r.Output:R},{r.FullOre:R},{r.FullPower:R},{r.Uranium:R},{r.Energy:R},{r.Chemicals:R},{r.Fuel:R},{r.PriceFactor:R},{r.OreBill:R},{r.PowerBill:R},{r.ChemicalBill:R}"));
        _samples++;
        foreach (var a in r.Areas)
        {
            _regions.WriteLine(FormattableString.Invariant(
                $"{day},{nation.Id},{a.Region},{a.Deposit:R},{a.Flow:R},{a.WithOre:R},{a.WithPower:R}"));
            _sites++;
        }
    }

    private static double Check(Nation n, string kind, double reconstructed, float actual, int day)
    {
        var difference = Math.Abs(reconstructed - actual);
        // The report accumulates float terms in double precision. The market
        // rounds after each addition, including the native path.
        if (!double.IsFinite(difference) || difference > .00001 * Math.Max(1, Math.Abs(actual)))
            throw new InvalidDataException($"Fuel {kind} disagrees for {n.Tag} at {day}: {actual:R} vs {reconstructed:R}.");
        return difference;
    }

    public void Dispose()
    {
        _world.FuelInspection = null;
        _nations.Dispose();
        _regions.Dispose();
        Console.WriteLine(FormattableString.Invariant(
            $"FUEL_INPUTS national={_samples} regional={_sites} max_demand_error={_maxDemand:R} max_output_error={_maxOutput:R}"));
    }
}
