// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DealOrForce.Simulation;

internal static class NetworkLanguageTests
{
    [TestSuite("--network-language-only", IncludeInDefaultRun = false,
        Description = "One 1986 Compact campaign through two takeovers and a new nation in three player languages.")]
    public static void Run()
    {
        using var catalogs = new ScenarioCatalogScope();
        string language = Loc.Language;
        var adapter = Loc.TextAdapter;
        try
        {
            Loc.TextAdapter = null;
            TestIsolation();
            var english = RunCampaign("english", null);
            RunCampaign("russian", english);
            RunCampaign("french", english);
        }
        finally
        {
            Loc.Language = language;
            Loc.TextAdapter = adapter;
        }
    }

    private static void TestIsolation()
    {
        Loc.Language = "russian";
        int version = Loc.Revision;
        string original = Loc.Get("country.LBN.name");
        Loc.TextAdapter = (_, text) => "touch " + text;
        try
        {
            using var storage = new Loc.StoredNameScope();
            Require(Loc.Get("country.LBN.name") == "Lebanon", "a stored name skips the mobile adapter");
            using (new Loc.StoredNameScope())
                Require(Loc.Language == Loc.DefaultLanguage, "nested national naming keeps the same vocabulary");
            string onReader = null;
            var thread = new Thread(() => onReader = Loc.Get("country.LBN.name"));
            thread.Start();
            thread.Join();
            Require(onReader == "touch " + original && Loc.Language == Loc.DefaultLanguage,
                "a reader on another thread keeps its own language and adapter");
        }
        finally { Loc.TextAdapter = null; }
        Require(Loc.Language == "russian" && Loc.Revision == version, "no language change escapes the worker");
    }

    private static List<ulong> RunCampaign(string language, List<ulong> reference)
    {
        Loc.Language = language;
        Require(MapCatalog.SetActiveMap(MapCatalog.CompactId), "Compact is available");
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1986"), 730);
        if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new InvalidOperationException(error);
        c.ConfigureSinglePlayer(c.NationByTag("FRA").Id);
        c.Defines.SaveTextFormat = false;
        c.IsPaused = false;
        var hashes = new List<ulong>();
        for (int day = 0; day <= 13; day++)
        {
            if (day > 0) c.TickDay();
            if (c.ElapsedDays != day || c.SimulationFault.Length > 0) throw new InvalidOperationException(c.SimulationFault);
            var fingerprint = CampaignFingerprint.ForNetwork(c);
            if (reference is not null && reference[day] != fingerprint)
                throw new InvalidOperationException($"Peers disagree on day {day} with interface language {language}.");
            hashes.Add(fingerprint);
        }
        c.IsPaused = true;
        var government = c.NationByTag("LNF");
        Require(government.CustomName == "Republic of Lebanon" && government.FoundNameId == "LBN",
            language + " stores the takeover consistently");
        Require(c.Nations.Any(n => n.FoundNameId == "io_x01" && n.FoundNameBase == "British Indian Ocean"),
            language + " stores the territorial name consistently");
        var saved = SaveSystem.ExportNetworkSnapshot(c, "");
        Loc.Language = "russian";
        Require(government.DisplayName == "Республика Ливан", "the player sees the translated successor");
        Loc.Language = "english";
        Require(government.DisplayName == "Republic of Lebanon" && CampaignFingerprint.ForNetwork(c) == hashes[^1],
            "translation changes neither the stored title nor the world");
        var restore = SaveSystem.ImportNetworkSnapshot(saved, "");
        Require(restore.Success, "a different language accepts the host snapshot");
        var next = restore.Campaign;
        if (!ScenarioWorldCheck.AttachMap(next, out var why)) throw new InvalidOperationException(why);
        Require(CampaignFingerprint.ForNetwork(next) == hashes[^1], "the restored peer agrees with the source");
        Loc.Language = "russian";
        var typed = next.NationByTag("LNF");
        typed.ExplicitCampaignName = true;
        Require(typed.DisplayName == "Republic of Lebanon" && CampaignFingerprint.ForNetwork(next) != hashes[^1],
            "authored text stays literal and identity changes are still detected");
        return hashes;
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
        Console.WriteLine("PASS network languages " + detail);
    }
}
