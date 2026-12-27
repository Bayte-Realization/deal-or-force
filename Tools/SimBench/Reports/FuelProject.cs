// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>K06. Both arms select the same eligible site from the settled market.
/// Only the treatment queues a single normal, paid order. No cash, workforce,
/// eligibility or AI settings are injected into either campaign.</summary>
internal sealed class FuelProject : IDisposable
{
    internal const int OrderDay = 731;
    private readonly BuildingKind _building;
    private readonly Commodity _fuel;
    private readonly bool _order;
    private readonly StreamWriter _samples, _arms;
    private Nation _customer;
    private ScenarioState _region;
    private ConstructionProject _contract;
    private int _finished, _cancelled;
    private readonly record struct Candidate(Nation Nation, ScenarioState Site, float Need, float Price);

    internal FuelProject(BuildingKind building, Commodity fuel, bool order, Func<string, string, StreamWriter> open)
    {
        _building = building;
        _fuel = fuel;
        _order = order;
        _samples = open("investment", "day,id,region,levels,treasury,balance,debt,gdp,other_queue,paid,progress,finished,cancelled,local_demand,local_supply,local_served,uranium_demand,uranium_served,arms_made,arms_demand");
        _arms = open("surplus", "day,id,made,demand");
    }

    internal void Observe(Campaign world)
    {
        int day = world.ElapsedDays;
        if (day < OrderDay) return;
        if (day == OrderDay) Start(world);
        if (_contract != null && _finished == 0 && _cancelled == 0 && !world.Construction.Contains(_contract))
        {
            if (_contract.Progress >= .999f && _contract.Paid >= _contract.Cost - .0001f) _finished = day;
            else _cancelled = day;
        }
        if (day == OrderDay || day == _finished || day == _cancelled || world.TradeRoutesDay == day)
            Record(world, day);
    }

    private IEnumerable<Candidate> Candidates(Campaign c)
    {
        foreach (var n in c.Nations)
        {
            if (n.RetiredDay >= 0 || !n.Market.TryGetValue(_fuel, out var fuel) || n.IsHuman) continue;
            float shortage = fuel.Demand * (1f - fuel.Satisfaction);
            if (shortage < .01f || !Supplied(n, Commodity.Uranium) ||
                !Supplied(n, Commodity.Energy) || !Supplied(n, Commodity.Chemicals)) continue;
            var region = c.StatesOf(n).ToArray()
                .Where(s => s.NationMapIndex == n.MapIndex && s.Population > 100_000 &&
                    ConstructionAdmission.Refusal(c, n, s, _building).Length == 0)
                .OrderByDescending(s => s.Population).ThenBy(s => s.MapIndex).FirstOrDefault();
            if (region == null) continue;
            float price = ConstructionCost.Of(c, n, region, _building);
            if (price > 0 && n.Treasury >= price) yield return new(n, region, shortage, price);
        }
    }

    private static bool Supplied(Nation n, Commodity good) =>
        n.Market.TryGetValue(good, out var q) && q.Satisfaction >= .85f && q.Production + q.Imports > q.Exports;

    private void Start(Campaign c)
    {
        var row = Candidates(c).OrderByDescending(x => x.Need).ThenBy(x => x.Nation.Id).FirstOrDefault();
        if (row.Nation == null) throw new InvalidDataException("No eligible paid expansion this week.");
        _customer = row.Nation;
        _region = row.Site;
        Console.WriteLine(FormattableString.Invariant(
            $"SUPPLY_PROJECT seed={c.Seed} day={c.ElapsedDays} tag={_customer.Tag} state={_region.MapIndex} price={row.Price:R} missing={row.Need:R} fp={CampaignFingerprint.Of(c):X16} rng={c.Random.State} order={_order}"));
        if (!_order) return;
        int count = c.Construction.Count;
        new QueueConstructionCommand
        {
            IssuerId = _customer.Id, StateMapIndex = _region.MapIndex, Building = _building
        }.Apply(c);
        if (c.Construction.Count != count + 1 || c.Construction[^1].Cost != row.Price)
            throw new InvalidDataException("No accepted construction contract at the quoted price.");
        _contract = c.Construction[^1];
    }

    private void Record(Campaign c, int day)
    {
        double demand = 0, served = 0, armsMade = 0, armsDemand = 0;
        foreach (var n in c.Nations)
        {
            if (n.RetiredDay >= 0) continue;
            if (n.Market.TryGetValue(Commodity.Uranium, out var u))
            {
                demand += u.Demand;
                served += (double)u.Satisfaction * u.Demand;
            }
            if (!n.Market.TryGetValue(Commodity.Arms, out var a)) continue;
            armsMade += a.Made;
            armsDemand += a.Demand;
            if (a.Demand > .0001f && a.Made >= a.Demand * 4)
                _arms.WriteLine(FormattableString.Invariant($"{day},{n.Id},{a.Made:R},{a.Demand:R}"));
        }
        var owner = _customer;
        int active = c.Construction.Count(p => p.NationId == owner.Id && p != _contract);
        var q = owner.Market.GetValueOrDefault(_fuel);
        int levels = _region.Buildings.GetValueOrDefault(_building);
        _samples.WriteLine(FormattableString.Invariant(
            $"{day},{owner.Id},{_region.MapIndex},{levels},{owner.Treasury:R},{owner.WeeklyBalance:R},{owner.PublicDebt:R},{owner.Gdp:R},{active},{_contract?.Paid:R},{_contract?.Progress:R},{_finished},{_cancelled},{q?.Demand:R},{q?.Made:R},{q?.Satisfaction:R},{demand:R},{served:R},{armsMade:R},{armsDemand:R}"));
    }

    public void Dispose()
    {
        _samples.Dispose();
        _arms.Dispose();
        Console.WriteLine(FormattableString.Invariant(
            $"SUPPLY_RESULT order={_order} paid={_contract?.Paid:R} finished={_finished} cancelled={_cancelled}"));
    }
}
