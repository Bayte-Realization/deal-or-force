using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>K01: copy settled values after each day. Never rerun a market or replay a construction order.</summary>
internal sealed class FuelTraceReport
{
    [SimBenchReport("--fuel-trace", SimBenchPhase.PostOpening, Order = 9429,
        Description = "K01 weekly nuclear fuel, trade and sites. Add --fuel-breakdown (K02–K04), --fuel-settlement (K05) or --fuel-project <building-id> [--order-project] (K06).")]
    public static int Run(SimBenchContext ctx)
    {
        var path = ctx.Arg("--fuel-trace");
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("--", StringComparison.Ordinal) ||
            ctx.Has("--fuel-control") || Path.Exists(path) || !CommodityCatalog.TryParse("NuclearFuel", out var fuel))
        {
            Console.Error.WriteLine("Use --fuel-trace <new-directory> alone with a catalogue containing NuclearFuel.");
            return 2;
        }
        BuildingKind kind = default;
        if (ctx.Has("--fuel-project") || ctx.Has("--order-project"))
        {
            if (ctx.Days < FuelProject.OrderDay || !ctx.Has("--fuel-project") ||
                !BuildingCatalog.TryParse(ctx.Arg("--fuel-project") ?? "", out kind) || ctx.Has("--fuel-breakdown"))
            {
                Console.Error.WriteLine("K06 needs at least 731 days and --fuel-project <building-id> [--order-project], independently of --fuel-breakdown.");
                return 2;
            }
        }
        Directory.CreateDirectory(path);
        using var weeks = Open("weekly", SummaryHeader);
        using var dates = Open("anniversaries", SummaryHeader);
        using var nations = Open("nations", "day,id,tag,made,drawn,stocked,stock,demand,imports,exports,satisfaction,price");
        using var trades = Open("routes", "day,seller,buyer,units,seller_value");
        using var built = Open("completed", "day,sequence,actor,building,place,power_plant");
        using var queue = Open("projects", "day,action,project,actor,state,building,cost,paid,progress");
        using var breakdown = ctx.Has("--fuel-breakdown") ? new FuelBreakdown(ctx.Campaign, fuel, Open) : null;
        using var ledger = ctx.Has("--fuel-settlement") ? new TradeNetwork.SupplyLedger(ctx.Campaign, fuel, Open) : null;
        using var project = ctx.Has("--fuel-project") ? new FuelProject(kind, fuel, ctx.Has("--order-project"), Open) : null;
        var observer = new FuelTraceReport(fuel, weeks, dates, nations, trades, built, queue);
        observer._breakdown = breakdown;
        var status = FuelSeries.Advance(ctx, world =>
        {
            project?.Observe(world);
            observer.Observe(world);
        });
        if (status == 0)
            Console.WriteLine($"FUEL_TRACE weeks={observer._weeks} routes={observer._routes} completed={observer._completed} plants={observer._plantsAdded}");
        return status;

        StreamWriter Open(string file, string header)
        {
            var stream = new StreamWriter(File.Open(Path.Combine(path, file + ".csv"), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            stream.WriteLine(header);
            return stream;
        }
    }

    private const string SummaryHeader =
        "day,market_day,made,drawn,stocked,stock,demand,imports,exports,routed,seller_value,served,coverage,available_to_users,plants,fuel_deposits,completed,plants_completed";

    private readonly Commodity _fuel;
    private FuelBreakdown _breakdown;
    private readonly StreamWriter _weekly, _dates, _nations, _trades, _built, _queue;
    private readonly string _powerPlant = BuildingCatalog.Get(BuildingKind.PowerPlant).Name;
    private HashSet<ConstructionProject> _previous = new(), _current = new();
    private long _sequence;
    private int _marketDay = -1, _weeks, _routes, _completed, _plantsAdded;

    private FuelTraceReport(Commodity fuel, StreamWriter weekly, StreamWriter dates, StreamWriter nations,
        StreamWriter trades, StreamWriter built, StreamWriter queue)
    {
        _fuel = fuel;
        (_weekly, _dates, _nations, _trades, _built, _queue) = (weekly, dates, nations, trades, built, queue);
    }

    private static string Csv(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";

    private void Observe(Campaign world)
    {
        var day = world.ElapsedDays;
        Construction(world);
        bool opening = day == 0;
        bool settled = world.TradeRoutesDay > _marketDay;
        bool anniversary = day % 365 == 0;
        if (!opening && !settled && !anniversary) return;
        if (world.TradeRoutesDay < 0 || world.TradeRoutesDay < _marketDay || (settled && world.TradeRoutesDay != day))
            throw new InvalidDataException($"Inconsistent market stamp on day {day}: {world.TradeRoutesDay}");
        _marketDay = world.TradeRoutesDay;

        // The opening market is a reference point, never one of the elapsed weeks.
        var record = !opening && settled;
        double routed = 0, value = 0;
        foreach (var leg in world.TradeRoutes)
        {
            if (leg.Commodity != _fuel) continue;
            routed += leg.Volume;
            value += leg.Value;
            if (!record) continue;
            _routes++;
            _trades.WriteLine(FormattableString.Invariant($"{day},{leg.SellerId},{leg.BuyerId},{leg.Volume:R},{leg.Value:R}"));
        }
        double made = 0, drawn = 0, stocked = 0, stock = 0, demand = 0, imports = 0, exports = 0, served = 0, available = 0;
        // Scan the quotes directly, without waking a retired country or refreshing an active index.
        foreach (var n in world.Nations)
        {
            if (!n.Market.TryGetValue(_fuel, out var q) || n.RetiredDay >= 0) continue;
            if (record) _breakdown?.Record(n, q);
            made += q.Made; // Production already includes the stock draw.
            drawn += q.Drawn;
            stocked += q.Stocked;
            stock += q.Stock;
            demand += q.Demand;
            imports += q.Imports;
            exports += q.Exports;
            served += (double)q.Satisfaction * q.Demand;
            available += Math.Clamp((double)q.Production + q.Imports - q.Exports, 0, q.Demand);
            if (record)
                _nations.WriteLine(FormattableString.Invariant($"{day},{n.Id},{Csv(n.Tag)},{q.Made:R},{q.Drawn:R},{q.Stocked:R},{q.Stock:R},{q.Demand:R},{q.Imports:R},{q.Exports:R},{q.Satisfaction:R},{q.Price:R}"));
        }

        int plants = 0;
        double deposits = 0;
        foreach (var state in world.States)
        {
            plants += state.Buildings.GetValueOrDefault(BuildingKind.PowerPlant);
            deposits += state.ResourceDeposits.GetValueOrDefault(_fuel);
        }
        var coverage = demand > 0 ? (served / demand).ToString("R", CultureInfo.InvariantCulture) : "";
        var row = FormattableString.Invariant($"{day},{_marketDay},{made:R},{drawn:R},{stocked:R},{stock:R},{demand:R},{imports:R},{exports:R},{routed:R},{value:R},{served:R},{coverage},{available:R},{plants},{deposits:R},{_completed},{_plantsAdded}");
        if (record)
        {
            _weekly.WriteLine(row);
            _weeks++;
        }
        if (!anniversary) return;
        _dates.WriteLine(row);
        _dates.Flush();
        _weekly.Flush();
        _built.Flush();
        _queue.Flush();
        _trades.Flush();
        _nations.Flush();
    }

    private void Construction(Campaign world)
    {
        // A cancellation, lost site or owner change can take an order off the queue.
        // Only construction_completed confirms commissioning. Catch any gap in the ring.
        var entries = world.Chronicle.Entries;
        if (world.ElapsedDays == 0)
        {
            if (entries.Count != 0) _sequence = entries[^1].Sequence;
        }
        else
        {
            var i = entries.Count;
            while (i > 0 && entries[i - 1].Sequence > _sequence) i--;
            for (; i < entries.Count; i++)
            {
                var fact = entries[i];
                if (fact.Sequence != _sequence + 1)
                    throw new InvalidDataException($"Chronicle gap before {fact.Sequence} on day {world.ElapsedDays}");
                _sequence = fact.Sequence;
                if (fact.Kind != "construction_completed") continue;
                bool power = fact.Subject == _powerPlant;
                _completed++;
                if (power) _plantsAdded++;
                _built.WriteLine(FormattableString.Invariant($"{fact.Day},{fact.Sequence},{fact.ActorId},{Csv(fact.Subject)},{Csv(fact.Place)},{(power ? 1 : 0)}"));
            }
        }

        // Keep project references for one day so that removing a paid site does not
        // hide its last instalment. Retain no references to the recycled trade rows.
        foreach (var project in world.Construction)
        {
            _current.Add(project);
            if (!_previous.Remove(project)) Project(project, world.ElapsedDays == 0 ? "initial" : "enter");
        }
        foreach (var project in _previous) Project(project, "exit");
        _previous.Clear();
        (_current, _previous) = (_previous, _current);

        void Project(ConstructionProject site, string action) =>
            _queue.WriteLine(FormattableString.Invariant($"{world.ElapsedDays},{action},{site.Id},{site.NationId},{site.StateMapIndex},{Csv(BuildingCatalog.IdOf(site.Building))},{site.Cost:R},{site.Paid:R},{site.Progress:R}"));
    }
}
