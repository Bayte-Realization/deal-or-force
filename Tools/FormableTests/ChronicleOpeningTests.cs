// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class ChronicleOpeningTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("A07 chronicle " + detail);
    }

    [TestSuite("--chronicle-opening-only", IncludeInDefaultRun = false,
        Description = "A07 historical titles remain readable after a same-day reform")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
            new ModLoader().ApplyCampaignData(c);
            CountryNames.Remember(c);
            var n = c.NationByTag("FRA");
            var guest = c.NationByTag("ESP");
            string Title() => CampaignChronicle.OpeningTitle(c, n);
            Check(Title().Length == 0, "no duplicate title before reform");
            c.Chronicle.Record(c, "state_visit", n.Id, guest.Id);
            var first = c.Chronicle.Entries[^1];
            Check(c.ChangePolitics(n.Id, "parliamentary_republic", "liberalism", out var reason), "reform " + reason);
            c.Chronicle.Record(c, "state_visit", n.Id, guest.Id);
            var last = c.Chronicle.Entries[^1];
            Check(first.Day == last.Day && first.ActorName == last.ActorName &&
                first.ActorName != n.DisplayName, "same-day records cannot date the name change");
            var count = c.Chronicle.Entries.Count;
            var fingerprint = CampaignFingerprint.Of(c);
            Check(Title() == "1854 · Second French Empire", "original title");
            Loc.Language = "russian";
            Check(Title() == "1854 · " + Loc.TextIn("russian", "country.FRA.name.1854"), "localized title");
            Check(c.Chronicle.Entries.Count == count && CampaignFingerprint.Of(c) == fingerprint, "read-only");
            n.CustomName = "Авторское имя";
            n.ExplicitCampaignName = true;
            Check(Title().Length == 0, "manual name");
            n.CustomName = "";
            n.ExplicitCampaignName = false;
            n.Name = "A custom scenario";
            Check(Title().Length == 0, "other origin");
            Console.WriteLine("PASS A07 confirmed opening title, reform, localization and unchanged historical records");
        }
        finally { Loc.Language = language; }
    }
}
