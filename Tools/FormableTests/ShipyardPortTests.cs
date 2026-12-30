// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class ShipyardPortTests
{
    private static readonly string[] Maps =
        { MapCatalog.CompactId, MapCatalog.TacticalId, MapCatalog.StandardId, MapCatalog.GeographicId };

    [TestSuite("--shipyard-ports-only", Order = 3401, IncludeInDefaultRun = false,
        Description = "1854 port picker, Prussian Gdańsk, occupied coasts and the British harbour directory")]
    public static void Run(string[] args)
    {
        const string prefix = "--shipyard-map=";
        var filter = args.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
        Require(filter == null || Maps.Contains(filter), "unknown profile");
        var previous = MapCatalog.ActiveMapId;
        var language = Loc.Language;
        try
        {
            foreach (var map in Maps)
                if (filter == null || filter == map) CheckMap(map);
        }
        finally
        {
            Loc.Language = language;
            MapCatalog.SetActiveMap(previous);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Shipyard ports " + detail);
    }

    private static void CheckMap(string id)
    {
        Require(MapCatalog.SetActiveMap(id), id);
        ProvinceOwnership.ResetCatalog();
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(ScenarioWorldCheck.AttachMap(c, out var diagnostic), diagnostic);
        var fingerprint = CampaignFingerprint.Of(c);
        var prussia = c.NationByTag("PRU");
        var uk = c.NationByTag("GBR");
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            CheckDanzig(c, prussia);
        }
        VerifyDirectory(c, uk, paged: true);
        VerifyDirectory(c, c.NationByTag("HAM"), paged: false);
        var inland = c.NationByTag("CHE");
        Require(new ShipyardPorts(c, inland).Resolve(-1) == -1 && Quoted(c, inland, -1) == -1, "inland nation");
        Require(CampaignFingerprint.Of(c) == fingerprint, "browsing changed the campaign");
        Console.WriteLine($"PASS shipyard {id} {diagnostic} day={c.ElapsedDays}");
    }

    private static int Quoted(Campaign c, Nation n, int port) => FleetQuote.For(c, n, new CommissionNewFleetCommand
    {
        IssuerId = n.Id, ProvinceId = port, Hulls = 5, Mode = MobilisationMode.Standard
    }).Harbour;

    private static void CheckDanzig(Campaign c, Nation n)
    {
        var book = VerifyDirectory(c, n, paged: false);
        int city = CityCatalog.IndexOf("gdansk_pol");
        Require(city >= 0, "missing Gdańsk");
        int port = CityCatalog.ProvincesOf(c.ProvinceMap)[city];
        int region = c.ProvinceMap.ProvinceToState[port];
        int first = book.FirstIn(region);
        Require(first != port && book.Resolve(port) == port, "port beyond first regional choice");
        var groups = book.Regions(port);
        var title = Loc.Language == "russian" ? "Западная Пруссия · Данциг" : "West Prussia · Danzig";
        Require(groups.Items[groups.Selected].Label.StartsWith(title + " (", StringComparison.Ordinal),
            "Danzig uses the historical region and port together");
        var row = AllChoices(book.Ports(first)).Single(x => x.Id == port);
        Require(row.Named && row.Label.StartsWith(CityCatalog.DisplayName(c, CityCatalog.All[city]), StringComparison.Ordinal),
            "wrong provincial city name");
        Require(Quoted(c, n, port) == port, "order goes to another harbour");
        CheckLostPort(c, n, port);
        Console.WriteLine($"PRU {MapCatalog.ActiveMapId} {Loc.Language} region={region} first={first} choice={row.Label}");
    }

    private static List<ShipyardPorts.Entry> AllChoices(ShipyardPorts.Page page)
    {
        var result = new List<ShipyardPorts.Entry> { page.Items[page.Selected] };
        for (int i = 0; i <= page.Last; i++)
        {
            var rows = page.Turn(i).Rows().ToArray();
            Require(rows.Length <= 7 && rows[0] == result[0], "pinned item and bounded popup");
            result.AddRange(rows.Skip(1));
        }
        Require(result.Count == page.Items.Count, "paging lost or duplicated rows");
        return result;
    }

    private static ShipyardPorts VerifyDirectory(Campaign c, Nation n, bool paged)
    {
        int[] actual = FleetQuote.Harbours(c, n).ToArray();
        var book = new ShipyardPorts(c, n);
        int active = book.Resolve(-1);
        Require(active == actual[0] && active == Quoted(c, n, -1), "changed default");
        var groups = book.Regions(active);
        var seen = new HashSet<int>();
        foreach (var region in AllChoices(groups))
        {
            var ports = book.Ports(book.FirstIn(region.Id));
            foreach (var port in AllChoices(ports))
            {
                Require(c.ProvinceMap.ProvinceToState[port.Id] == region.Id, "wrong region");
                Require(seen.Add(port.Id) && book.Resolve(port.Id) == port.Id, "duplicate or unselectable");
            }
        }
        Require(seen.SetEquals(actual), "directory differs from FleetQuote");
        Require(!paged || groups.Last > 0, "large fleet did not exercise page controls");
        CheckHotPath(c, n, book);
        Console.WriteLine($"PORTS {n.Tag} valid={actual.Length} regions={groups.Items.Count} first={active}");
        return book;
    }

    private static void CheckLostPort(Campaign c, Nation n, int port)
    {
        var uk = c.NationByTag("GBR");
        var other = new ShipyardPorts(c, uk);
        var domestic = new ShipyardPorts(c, n);
        var holder = c.ProvinceController[port];
        var owner = c.ProvinceMap.ProvinceToNation[port];
        try
        {
            c.SetProvinceController(port, (ushort)uk.MapIndex);
            Require(!domestic.Reusable(c, n) && other.Reusable(c, uk), "capture did not update only affected ports");
            CheckUnavailable(c, n, port);
            c.SetProvinceController(port, holder);
            Require(other.Reusable(c, uk), "foreign control invalidated unrelated UK directory");
            c.ProvinceMap.ProvinceToNation[port] = (ushort)uk.MapIndex;
            CheckUnavailable(c, n, port);
        }
        finally
        {
            c.ProvinceController[port] = holder;
            c.ProvinceMap.ProvinceToNation[port] = owner;
        }
    }

    private static void CheckUnavailable(Campaign c, Nation n, int port)
    {
        var book = new ShipyardPorts(c, n);
        Require(book.Resolve(port) == Quoted(c, n, -1) && Quoted(c, n, port) < 0, "lost port still shown");
    }

    private static void CheckHotPath(Campaign c, Nation n, ShipyardPorts book)
    {
        Require(book.Reusable(c, n), "unnecessary initial rebuild");
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2048; i++)
            if (!book.Reusable(c, n)) throw new InvalidOperationException("stale port directory");
        Require(GC.GetAllocatedBytesForCurrentThread() == start, "unchanged directory check allocated");
    }
}
