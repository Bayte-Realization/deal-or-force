// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class WarSupportReviewTests
{
    [TestSuite("--war-support-review-only", IncludeInDefaultRun = false,
        Description = "Settled support in percentage points, clipping, hot seats and observers")]
    internal static void Run()
    {
        var language = Loc.Language;
        try { Check(); }
        finally { Loc.Language = language; }
        Console.WriteLine("PASS settled war support in both languages and both seats");
    }

    private static void Check()
    {
        Loc.Language = "english";
        var c = new Campaign(367);
        c.Defines.EconomyTickDays = 7;
        var a = c.AddNation(new Nation { Tag = "A", MapIndex = 1, Population = 1000000, Gdp = 100, WarSupport = .99998f });
        var b = c.AddNation(new Nation { Tag = "B", MapIndex = 2, Population = 1000000, Gdp = 100, WarSupport = .00001f });
        c.SetPlayer(a.Id);
        c.AddHumanSeat(b.Id);

        void Day(int day) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
        string Read(Nation n)
        {
            var before = CampaignFingerprint.Of(c);
            var text = EconomySystem.DescribeWarSupport(c, n);
            if (before != CampaignFingerprint.Of(c)) throw new Exception("Reading changed the campaign.");
            return text;
        }
        void Close(Nation n, float change)
        {
            var final = M.Clamp01(n.WarSupport + change);
            WarSupportReview.Close(c, n, change, final);
            n.WarSupport = final;
        }
        void Pay(Nation n, float change)
        {
            var before = n.WarSupport;
            n.WarSupport = M.Clamp01(before + change);
            WarSupportReview.RecordDay(n, before, change);
        }

        Close(a, 0f);
        Close(b, 0f);
        if (!Read(a).Contains("Waiting")) throw new Exception("An incomplete review was reported.");
        for (int day = 1; day <= 7; day++)
        {
            Day(day);
            Pay(a, .0002f / 7f);
            Pay(b, 0f);
        }
        Close(a, -.00002f);
        Close(b, -.00008f);
        var first = Read(a);
        if (a.WarSupportDrivers.Total != 0f || !first.Contains("  0 pp") ||
            !first.Contains("+0.002 pp") || !first.Contains("−0.002 pp") || !first.Contains("100%"))
            throw new Exception("The ceiling payment was counted twice. " + first);
        if (Read(b).Contains("review")) throw new Exception("Another seat's figures are visible.");
        c.TakeSeat(1);
        Loc.Language = "russian";
        var second = Read(b);
        if (!second.Contains("−0,001") || !second.Contains("0 %") || !second.Contains("Кабинет") ||
            Read(a).Contains("Кабинет"))
            throw new Exception("Wrong floor, language or seat. " + second);
        Loc.Language = "english";
        c.TakeSeat(0);
        if (Read(a) != first) throw new Exception("Switching seats rewrote the completed review.");
        c.ObserverMode = true;
        if (Read(a).Contains("Cabinet")) throw new Exception("An observer saw private details.");
        c.ObserverMode = false;

        for (int day = 8; day <= 14; day++)
        {
            Day(day);
            Pay(a, 0f);
            Pay(b, 0f);
        }
        a.WarSupport -= .001f;
        Close(a, MathF.BitDecrement(a.WarSupport) - a.WarSupport);
        Close(b, -.00008f);
        var next = Read(a);
        if (!next.Contains("Other changes  −0.1 pp") || !next.Contains("Loss below 0.001 pp") ||
            next.Contains("100%") || next.Contains("−0 pp"))
            throw new Exception("An external change or a small negative contribution was lost. " + next);
        c.TakeSeat(1);
        var floor = Read(b);
        if (!floor.Contains("0%") || !floor.Contains("  0 pp") || floor.Contains("−"))
            throw new Exception("A fully clipped loss was charged again. " + floor);

        for (int day = 15; day <= 21; day++)
        {
            Day(day);
            Pay(b, day == 15 ? .8f : 0f);
        }
        Close(b, .2f);
        if (b.WarSupport != 1f || Read(b).Contains("capped"))
            throw new Exception("A payment that exactly fits the ceiling was marked as clipped.");
    }
}
