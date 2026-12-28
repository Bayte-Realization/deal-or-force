// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static partial class SupplyWeek
{
    [SimBenchReport("--input-week", SimBenchPhase.PostOpening, Order = 9435,
        Description = "K07/K08. Load an --input-week-save directory. Set --input-out to a NEW directory; 7 days = chips only.")]
    public static int Measure(SimBenchContext ctx)
    {
        var path = ctx.Arg("--input-week");
        var output = ctx.Arg("--input-out");
        if (ctx.Days < 7 || ctx.Days % 7 != 0 || string.IsNullOrWhiteSpace(path) ||
            !File.Exists(Path.Combine(path, Snapshot)) || string.IsNullOrWhiteSpace(output) ||
            output.StartsWith("--", StringComparison.Ordinal) || Path.Exists(output)) return 2;
        var meta = File.ReadLines(Path.Combine(path, "stamp.csv")).Skip(1).Single();
        var bytes = File.ReadAllBytes(Path.Combine(path, Snapshot));
        Campaign Copy()
        {
            var loaded = SaveSystem.ImportNetworkSnapshot(bytes, Stamp);
            if (loaded.Campaign == null || !string.IsNullOrEmpty(loaded.Warning))
                throw new InvalidDataException($"Unable to restore the settled week. {loaded.Warning}");
            var c = loaded.Campaign;
            if (!BenchChecks.AttachMap(c)) throw new InvalidDataException("A bound province map is required.");
            var stamp = Identify(c);
            if (stamp != meta || c.Seed != ctx.Seed || c.ElapsedDays != c.TradeRoutesDay ||
                c.Defines.EconomyTickDays != 7)
                throw new InvalidDataException($"Saved {meta}, received {stamp}. Requested seed {ctx.Seed}, market day {c.TradeRoutesDay}, period {c.Defines.EconomyTickDays}.");
            return c;
        }

        // Every live order starts from the same bytes. This copy is reserved
        // for independent measurements on the exact same staffed sites.
        var frozen = Copy();
        Console.WriteLine($"SUPPLY_REPLAY {meta} days={ctx.Days}");
        Directory.CreateDirectory(output);
        Chips(output, frozen, Copy);
        if (ctx.Days > 7) Batteries(output, frozen, Copy, ctx.Days);
        if (Identify(frozen) != meta) throw new InvalidDataException("A plant trial changed the frozen market.");
        Console.WriteLine($"SUPPLY_VERIFIED {meta}");
        return 0;
    }

    private static string Identify(Campaign c) => FormattableString.Invariant(
        $"{c.Seed},{c.ElapsedDays},{CampaignFingerprint.Of(c):X16},{c.Random.State}");

    private static StreamWriter Open(string folder, string name, string header)
    {
        var writer = new StreamWriter(File.Open(Path.Combine(folder, name + ".csv"), FileMode.CreateNew, FileAccess.Write));
        writer.WriteLine(header);
        return writer;
    }

    private static void Row(StreamWriter sink, params object[] fields)
    {
        sink.WriteLine(string.Join(',', fields.Select(x => x switch
        {
            string s => EraAudit.CsvEscape(s),
            float f => f.ToString("R", CultureInfo.InvariantCulture),
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            _ => Convert.ToString(x, CultureInfo.InvariantCulture)
        })));
    }

    private static void Advance(Campaign c)
    {
        int day = c.ElapsedDays;
        c.IsPaused = false;
        c.TickDay();
        if (c.ElapsedDays != day + 1 || !string.IsNullOrEmpty(c.SimulationFault))
            throw new InvalidDataException($"Stopped after day {day}. {c.SimulationFault}");
    }

    private static void Order(Campaign c, Nation buyer, string good, Nation partner = null)
    {
        var setting = partner == null ? TradeDesk.ImportPriority : TradeDesk.Preference;
        var order = new SetTradeInstructionCommand { IssuerId = buyer.Id, GoodId = good,
            PartnerTag = partner?.Tag ?? "", Setting = setting, Value = TradeDesk.Of(setting).Maximum };
        order.Apply(c);
        if (!order.Accepted || order.Applied != order.Value)
            throw new InvalidDataException($"Refused {buyer.Tag} {good} {setting}.");
    }

    private static float TreasuryShare(Campaign c, Nation n) =>
        c.Defines.MarketTreasuryTradeShare * HistoricalMarkets.TreasuryScale(c, n);

    // Re-run the same regional recipes with actual staffing, allocation, damage,
    // outlet and method. Production and demand here are temporary accumulators.
    private sealed class Plant
    {
        private readonly Campaign _world;
        private readonly Nation _owner;
        private readonly Commodity _product;
        private readonly ProductionAllocation _allocation;
        private readonly ScenarioState _site;
        private readonly float _factor;
        public int Site => _site.MapIndex;
        public float Original { get; }

        public Plant(Campaign c, Nation owner, string product, int? sameSite = null)
        {
            _world = c;
            _owner = owner;
            _product = Good(product);
            var states = HeldRegions.EconomyOf(c, owner, refresh: false);
            _allocation = ProductionProgramme.Allocate(states, owner);
            foreach (var state in states.OrderBy(x => x.MapIndex))
            {
                if (sameSite.HasValue && state.MapIndex != sameSite.Value) continue;
                var factor = MarketSystem.RegionOutputFactor(c, owner, state);
                float quantity = Run(state, factor);
                if (quantity <= Original) continue;
                Original = quantity;
                _site = state;
                _factor = factor;
            }
            if (_site == null || owner.Market[_product].Made <= 0f)
                throw new InvalidDataException($"No working {product} site for {owner.Tag}.");
        }

        public float At(params (string Name, float Share)[] inputs)
        {
            var restore = inputs.Select(x => _owner.Market[Good(x.Name)]).Select(q => (q, q.Satisfaction)).ToArray();
            try
            {
                for (int i = 0; i < inputs.Length; i++) restore[i].q.Satisfaction = inputs[i].Share;
                return Run(_site, _factor);
            }
            finally
            {
                foreach (var (quote, share) in restore) quote.Satisfaction = share;
            }
        }

        private float Run(ScenarioState site, float factor)
        {
            var totals = _owner.Market.Values.Select(q => (q, q.Production, q.Demand)).ToArray();
            var old = (site.RegionalOutputValue, site.RegionalIntermediateBurn, ProductionChains.Defines);
            try
            {
                ProductionChains.Defines = _world.Defines;
                foreach (var (q, _, _) in totals) q.Production = q.Demand = 0;
                var prepared = ProductionChains.PrepareRegions(_owner, _world.Defines, ProductionChains.Secondary(_world));
                ProductionChains.RunRegion(_owner, site, factor, _allocation, prepared, _world.Defines);
                var result = _owner.Market[_product].Production;
                if (!float.IsFinite(result)) throw new InvalidDataException("Nonfinite plant production.");
                return result;
            }
            finally
            {
                foreach (var (q, output, demand) in totals) (q.Production, q.Demand) = (output, demand);
                (site.RegionalOutputValue, site.RegionalIntermediateBurn, ProductionChains.Defines) = old;
            }
        }
    }
}
