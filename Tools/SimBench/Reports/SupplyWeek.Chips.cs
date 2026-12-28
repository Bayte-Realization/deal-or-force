// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static partial class SupplyWeek
{
    private static void Chips(string output, Campaign frozen, Func<Campaign> copy)
    {
        const string gas = "NobleGases", tools = "ChipTools";
        var tool = Good(tools);
        var chips = Good("AdvancedChips");
        var producers = frozen.Nations.Where(n => n.RetiredDay < 0 && frozen.HasOwnedLand(n) &&
                n.Market[Good(gas)].Demand > 0 && n.Market[tool].Demand > 0 && n.Market[chips].Made > 0)
            .OrderByDescending(n => n.Market[chips].Made).ThenBy(n => n.Id).ToArray();
        // Keep one positive and one saturated control on the same week.
        var scarce = producers.First(n => n.Market[Good(gas)].IsShortage && n.Market[tool].IsShortage);
        var full = producers.First(n => n.Market[Good(gas)].Satisfaction == 1 && n.Market[tool].Satisfaction == 1);

        using var gaps = Open(output, "chip_sites",
            "day,tag,state,good,gas,tools,gallium,silica,chemicals,energy,demand,import,price,gap,gap_value,actual,full,over");
        using var live = Open(output, "chip_orders",
            "day,tag,state,good,priority,gas,tools,volume,direct,value,trade_debit,duty,trade_balance,treasury,national,site,fp");
        var normal = copy();
        Settle(normal);
        foreach (var n in new[] { scarce, full })
        {
            var site = new Plant(frozen, n, "AdvancedChips");
            var buyer = normal.NationById(n.Id);
            var fixedSite = new Plant(normal, buyer, "AdvancedChips", site.Site);
            foreach (string name in new[] { gas, tools })
            {
                var good = Good(name);
                var q = n.Market[good];
                float gap = q.Demand * (1f - q.Satisfaction);
                float all = site.At((name, 1)), more = site.At((name, 1.1f));
                if (all != more || site.At((name, q.Satisfaction)) != site.Original ||
                    (gap <= 0 ? all != site.Original : all <= site.Original))
                    throw new InvalidDataException($"Unexpected response to {name} in {n.Tag}.");
                float S(string id) => n.Market[Good(id)].Satisfaction;
                Row(gaps, frozen.ElapsedDays, n.Tag, site.Site, name, S(gas), S(tools),
                    S("Gallium"), S("Silica"), S("Chemicals"), S("Energy"), q.Demand, q.Imports, q.Price,
                    gap, gap * q.Price, site.Original, all, more);

                var test = copy();
                var target = test.NationById(n.Id);
                Order(test, target, name);
                Settle(test);
                // The first new clearing uses the old stock and supply factors.
                // On that exact week only the selected input may differ here.
                if (buyer.Market[chips].Made != target.Market[chips].Made ||
                    buyer.Market[Good(name == gas ? tools : gas)].Satisfaction !=
                    target.Market[Good(name == gas ? tools : gas)].Satisfaction)
                    throw new InvalidDataException("A second input or production moved before the order settled.");
                Record(normal, buyer);
                Record(test, target);

                void Record(Campaign c, Nation country)
                {
                    var r = country.Market[good];
                    double direct = c.TradeRoutes.Where(x => x.Commodity == good && x.BuyerId == n.Id).Sum(x => (double)x.Volume);
                    float value = r.Imports * r.Price, share = TreasuryShare(c, country);
                    float result = fixedSite.At((name, r.Satisfaction));
                    float priority = TradeDesk.ForGood(country, good, TradeDesk.ImportPriority);
                    Row(live, c.ElapsedDays, n.Tag, fixedSite.Site, name, priority, country.Market[Good(gas)].Satisfaction,
                        country.Market[tool].Satisfaction, r.Imports, direct, value, value * share, MarketSystem.DutyOf(country, r) * share,
                        country.WeeklyTradeBalance, country.Treasury, country.Market[chips].Made, result, $"{CampaignFingerprint.Of(c):X16}");
                }
            }
        }

        static void Settle(Campaign c)
        {
            for (int i = 0; i < 7; i++) Advance(c);
            if (c.ElapsedDays != c.TradeRoutesDay) throw new InvalidDataException("Missing chip market.");
        }
    }
}
