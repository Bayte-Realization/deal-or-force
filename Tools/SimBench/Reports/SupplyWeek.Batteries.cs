// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static partial class SupplyWeek
{
    private const BuildingKind Mine = BuildingKind.ExtractionIndustry;
    private readonly record struct Plan(int Buyer, int Seller, int Partner, int Region, float Price);

    private static Plan ChooseMine(Campaign c)
    {
        Commodity li = Good("Lithium"), ni = Good("Nickel"), co = Good("Cobalt"), cells = Good("Batteries");
        var consumers = c.Nations.Where(n => n.RetiredDay < 0 && c.HasOwnedLand(n) &&
                n.Market[li].IsShortage && n.Market[li].Imports > 0 && n.Market[cells].Made > 0 &&
                n.Market[ni].IsShortage && n.Market[co].IsShortage && TradeNetwork.AdditionalImportRoom(c, n, n.Market[li]) > .0001f)
            .OrderByDescending(n => n.Market[li].Demand * (1f - n.Market[li].Satisfaction)).ThenBy(n => n.Id);
        foreach (var buyer in consumers)
        {
            var lanes = c.TradeRoutes.Where(x => x.BuyerId == buyer.Id).ToArray();
            var partners = lanes.Select(x => x.SellerId).Distinct().Select(id => c.NationById(id))
                .Where(n => n != null && CanBuy(c, buyer, n, li) && Unsold(n, li) > .0001f)
                .OrderByDescending(n => Unsold(n, li)).ThenBy(n => n.Id).ToArray();
            if (partners.Length == 0) continue;
            foreach (var lane in lanes.Where(x => x.Commodity == li).OrderByDescending(x => x.Volume).ThenBy(x => x.SellerId))
            {
                var partner = partners.FirstOrDefault(x => x.Id != lane.SellerId);
                if (partner == null) continue;
                var seller = c.NationById(lane.SellerId);
                var sites = c.StatesOf(seller).ToArray().Where(s => s.ResourceDeposits.GetValueOrDefault(li) > 0f &&
                        s.NationMapIndex == seller.MapIndex && ConstructionAdmission.Refusal(c, seller, s, Mine).Length == 0)
                    .OrderByDescending(s => s.ResourceDeposits[li]).ThenBy(s => s.MapIndex);
                foreach (var site in sites)
                {
                    float price = ConstructionCost.Of(c, seller, site, Mine);
                    if (price > 0 && seller.Treasury >= price)
                        return new(buyer.Id, seller.Id, partner.Id, site.MapIndex, price);
                }
            }
        }
        throw new InvalidDataException("No buyer with an actual supplier, a separate unsold offer and a payable site. Do not treat held stock as a sale.");
    }

    private static float Unsold(Nation n, Commodity good) =>
        MathF.Max(0, TradeTermsCatalog.Spare(n, good) - n.Market[good].Exports);

    private static bool CanBuy(Campaign c, Nation buyer, Nation seller, Commodity good)
    {
        var tie = CampaignDiplomacy.Peek(c, buyer.Id, seller.Id);
        return tie?.Stance != DiplomaticStance.AtWar && tie is not { EmbargoByA: true } and not { EmbargoByB: true }
            && !TradeDesk.Forbidden(buyer, seller, good) && TradeDesk.PriceIsAcceptable(buyer, seller, good, seller.Market[good].Price)
            && TradeDesk.ForPartner(seller, buyer.Tag, good, TradeDesk.Preference) > 0;
    }

    private static void Batteries(string output, Campaign frozen, Func<Campaign> copy, int days)
    {
        var plan = ChooseMine(frozen);
        var customer = frozen.NationById(plan.Buyer);
        var factory = new Plant(frozen, customer, "Batteries");
        using var factors = Open(output, "battery_site", "day,tag,state,full_inputs,actual,adjusted");
        foreach (var test in new[] { "Lithium", "Nickel", "Cobalt", "Lithium+Nickel", "Lithium+Cobalt", "Lithium+Nickel+Cobalt",
                                     "Lithium+Nickel+Cobalt+Copper+Energy+Graphite+Manganese" })
        {
            var amount = factory.At(test.Split('+').Select(x => (x, 1f)).ToArray());
            if (amount < factory.Original) throw new InvalidDataException("Assured inputs reduced production.");
            Row(factors, frozen.ElapsedDays, customer.Tag, factory.Site, test, factory.Original, amount);
        }

        using var weeks = Open(output, "batteries",
            "arm,day,buyer,imports,direct,seller_value,price,bill,debit,duty,stock,demand,room,li,ni,co,graphite,manganese,copper,energy,lag_li,site_li,batteries,trade,balance,cash,priority,preference");
        using var sources = Open(output, "mines",
            "arm,day,source,tag,made,demand,stock,capacity,sold,free,buyer_delivery,buyer_value,cash,balance,deposit_state,levels,cost,paid,progress,finished");
        using var lanes = Open(output, "battery_lanes", "arm,day,seller,volume,seller_value,capacity,sold,free");
        // Preference can redirect a delivery without increasing total imports.
        // Test priority and its interaction for one week, separately from the
        // main comparison. A priority order alone need not reach this partner.
        foreach (var arm in new[] { "control", "mine", "buy", "priority", "both" })
            Branch(copy(), plan, factory, arm, arm is "priority" or "both" ? 7 : days, weeks, sources, lanes);
    }

    private static void Branch(Campaign c, Plan plan, Plant factory, string arm, int days, StreamWriter weeks, StreamWriter sources,
        StreamWriter lanes)
    {
        Commodity li = Good("Lithium"), cells = Good("Batteries");
        var buyer = c.NationById(plan.Buyer);
        var seller = c.NationById(plan.Seller);
        var partner = c.NationById(plan.Partner);
        var site = c.StateByMapIndex(plan.Region);
        int start = c.ElapsedDays, finished = 0;
        float lag = buyer.Market[li].Satisfaction;
        double imports = 0, partnerVolume = 0, cost = 0, output = 0;
        ConstructionProject contract = null;
        if (arm == "mine")
        {
            int count = c.Construction.Count;
            new QueueConstructionCommand { IssuerId = seller.Id, StateMapIndex = plan.Region, Building = Mine }.Apply(c);
            if (c.Construction.Count != count + 1 || c.Construction[^1].Cost != plan.Price)
                throw new InvalidDataException("A paid construction order at the quoted price is required.");
            contract = c.Construction[^1];
        }
        if (arm is "buy" or "both") Order(c, buyer, "Lithium", partner);
        if (arm is "both" or "priority") Order(c, buyer, "Lithium");

        for (int i = 0; i <= days; i++)
        {
            if (i > 0) Advance(c);
            if (contract != null && finished == 0 && !c.Construction.Contains(contract))
            {
                if (contract.Progress < .999f || contract.Paid < contract.Cost - .0001f)
                    throw new InvalidDataException($"Mine cancelled on {c.ElapsedDays}.");
                finished = c.ElapsedDays;
            }
            if (i % 7 != 0) continue;
            if (c.TradeRoutesDay != start + i) throw new InvalidDataException("Missing battery market.");
            var q = buyer.Market[li];
            var purchases = c.TradeRoutes.Where(x => x.Commodity == li && x.BuyerId == buyer.Id).ToArray();
            double direct = purchases.Sum(x => (double)x.Volume), value = purchases.Sum(x => (double)x.Value);
            if (direct > q.Imports + .0001f) throw new InvalidDataException("Direct deliveries exceed all imports.");
            float bill = q.Imports * q.Price, share = TreasuryShare(c, buyer);
            if (i > 0)
            {
                imports += q.Imports;
                partnerVolume += purchases.Where(x => x.SellerId == partner.Id).Sum(x => (double)x.Volume);
                cost += bill;
                output += buyer.Market[cells].Made;
            }
            float priority = TradeDesk.ForGood(buyer, li, TradeDesk.ImportPriority);
            float preference = TradeDesk.ForPartner(buyer, partner.Tag, li, TradeDesk.Preference);
            // This week's production still responds to the previous clearing.
            // Exclude the opening observation from all interval totals.
            float fixedOutput = factory.At(("Lithium", lag));
            float S(string name) => buyer.Market[Good(name)].Satisfaction;
            Row(weeks, arm, c.ElapsedDays, buyer.Tag, q.Imports, direct, value, q.Price, bill,
                bill * share, MarketSystem.DutyOf(buyer, q) * share, q.Stock, q.Demand,
                TradeNetwork.AdditionalImportRoom(c, buyer, q), q.Satisfaction, S("Nickel"), S("Cobalt"),
                S("Graphite"), S("Manganese"), S("Copper"), S("Energy"), lag, fixedOutput,
                buyer.Market[cells].Made, buyer.WeeklyTradeBalance, buyer.WeeklyBalance, buyer.Treasury, priority, preference);
            lag = q.Satisfaction;
            foreach (var lane in purchases)
            {
                var origin = c.NationById(lane.SellerId);
                Row(lanes, arm, c.ElapsedDays, origin.Tag, lane.Volume, lane.Value,
                    TradeTermsCatalog.Spare(origin, li), origin.Market[li].Exports, Unsold(origin, li));
            }
            Record(seller, true);
            Record(partner, false);

            void Record(Nation n, bool main)
            {
                var r = n.Market[li];
                var leg = purchases.Where(x => x.SellerId == n.Id).ToArray();
                double amount = leg.Sum(x => (double)x.Volume), worth = leg.Sum(x => (double)x.Value);
                var order = main ? contract : null;
                Row(sources, arm, c.ElapsedDays, main ? "mine" : "alternate", n.Tag, r.Made, r.Demand, r.Stock,
                    TradeTermsCatalog.Spare(n, li), r.Exports, Unsold(n, li), amount, worth, n.Treasury, n.WeeklyBalance,
                    main ? plan.Region : -1, main ? site.Buildings.GetValueOrDefault(Mine) : 0,
                    order?.Cost ?? 0, order?.Paid ?? 0, order?.Progress ?? 0, main ? finished : 0);
            }
        }
        Console.WriteLine(FormattableString.Invariant(
            $"SUPPLY_ARM arm={arm} world={Identify(c)} mine_finished={finished} paid={contract?.Paid ?? 0:R} imports={imports:R} partner={partner.Tag} received={partnerVolume:R} bill={cost:R} batteries={output:R}"));
        if (arm == "buy" && partnerVolume <= 0)
            throw new InvalidDataException("The preferred partner did not deliver. An order alone is not a purchase.");
    }
}
