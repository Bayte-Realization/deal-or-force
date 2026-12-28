// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Capture one settled market and its three preceding observations. K07 uses
/// day 2562, the first complete market week of the eighth simulation year.</summary>
internal static partial class SupplyWeek
{
    private const string Snapshot = "input-week.bin";
    private const string Stamp = "components-week";
    private static readonly string[] Goods = { "Lithium", "Nickel", "Cobalt", "Graphite", "Manganese",
        "Copper", "Energy", "Batteries", "NobleGases", "ChipTools", "Gallium", "Silica", "Chemicals", "AdvancedChips" };

    [SimBenchReport("--input-week-save", SimBenchPhase.PostOpening, Order = 9434,
        Description = "K07/K08. Capture a settled market to a NEW directory. Example: 2562 20260830 --input-week-save snapshot")]
    public static int Capture(SimBenchContext ctx)
    {
        var path = ctx.Arg("--input-week-save");
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("--", StringComparison.Ordinal) || Path.Exists(path) ||
            ctx.Campaign.ProvinceMap is null || ctx.Days < 28 || ctx.Days % 7 != 0) return 2;
        Directory.CreateDirectory(path);
        using var prices = Open(path, "quotes", "day,id,tag,good,made,drawn,stock,stocked,demand,imports,exports,price,filled,outlet,treasury,gdp,balance,staffed");
        using var trades = Open(path, "lanes", "day,seller,buyer,good,volume,value");
        var ids = Goods.ToDictionary(Good, key => key);
        int status = FuelSeries.Advance(ctx, c =>
        {
            if (c.ElapsedDays + 21 < ctx.Days || c.ElapsedDays != c.TradeRoutesDay) return;
            foreach (var n in c.Nations)
            {
                if (!c.HasOwnedLand(n) || n.RetiredDay >= 0) continue;
                foreach (var (good, name) in ids)
                {
                    if (!n.Market.TryGetValue(good, out var q)) continue;
                    prices.WriteLine(FormattableString.Invariant(
                        $"{c.ElapsedDays},{n.Id},{EraAudit.CsvEscape(n.Tag)},{name},{q.Made:R},{q.Drawn:R},{q.Stock:R},{q.Stocked:R},{q.Demand:R},{q.Imports:R},{q.Exports:R},{q.Price:R},{q.Satisfaction:R},{q.Outlet:R},{n.Treasury:R},{n.Gdp:R},{n.WeeklyBalance:R},{n.EmployedShare:R}"));
                }
            }
            foreach (var route in c.TradeRoutes)
                if (ids.TryGetValue(route.Commodity, out string name))
                    trades.WriteLine(FormattableString.Invariant(
                        $"{c.ElapsedDays},{route.SellerId},{route.BuyerId},{name},{route.Volume:R},{route.Value:R}"));
        });
        if (status != 0) return status;
        var source = ctx.Campaign;
        if (source.TradeRoutesDay != ctx.Days) throw new InvalidDataException("A settled market is required.");
        var fp = CampaignFingerprint.Of(source);
        var rng = source.Random.State;
        var bytes = SaveSystem.ExportNetworkSnapshot(source, Stamp);
        if (bytes.Length == 0) throw new InvalidDataException("Missing world snapshot.");
        using (var stream = File.Open(Path.Combine(path, Snapshot), FileMode.CreateNew, FileAccess.Write)) stream.Write(bytes);
        using var meta = Open(path, "stamp", "seed,day,fp,rng");
        meta.WriteLine(FormattableString.Invariant($"{source.Seed},{source.ElapsedDays},{fp:X16},{rng}"));
        if (CampaignFingerprint.Of(source) != fp || source.Random.State != rng)
            throw new InvalidDataException("Recording changed its source.");
        Console.WriteLine($"SUPPLY_CAPTURE day={source.ElapsedDays} fp={fp:X16} rng={rng} bytes={bytes.Length}");
        return 0;
    }

    private static Commodity Good(string id) => CommodityCatalog.TryParse(id, out var good)
        ? good : throw new InvalidDataException("Unknown commodity " + id);
}
