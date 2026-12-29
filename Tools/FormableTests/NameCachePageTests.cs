// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class NameCachePageTests
{
    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException(detail);
    }

    [TestSuite("--name-cache-pages-only", IncludeInDefaultRun = false,
        Description = "A07 growth, shrinking, invalidation and campaign isolation of name rows")]
    public static void Run()
    {
        var rows = new NameCachePages<int>();
        for (int i = 0; i < 10_000; i++)
        {
            rows.Prepare(i + 1, false);
            Check(rows[i] == 0, "new row");
            rows[i] = i + 1;
        }
        foreach (int keep in new[] { 5_000, 1_000, 64, 63, 1, 0 })
        {
            rows.Prepare(keep, false);
            rows.Prepare(10_000, false);
            for (int i = 0; i < 10_000; i++)
                Check(rows[i] == (i < keep ? i + 1 : 0), "retained prefix and discarded tail");
        }
        rows[0] = rows[9999] = 7;
        rows.Prepare(10_000, true);
        Check(rows[0] == 0 && rows[9999] == 0, "changed catalog");

        var first = new Campaign(42).Caches.SnapshotNames;
        var second = new Campaign(43).Caches.SnapshotNames;
        Check(!ReferenceEquals(first, second), "independent campaigns");
        var n = new Nation { Tag = "XA1", Name = "Port", CustomName = "North" };
        first.Prepare(4891);
        Check(first.Get(n, 4890) == "North", "first campaign");
        first.Prepare(4892);
        n.CustomName = "South";
        second.Prepare(1);
        Check(second.Get(n, 0) == "South", "new campaign");
        Check(first.Get(n, 4891) == "South", "new row");
        n.CustomName = "North";
        Check(first.Get(n, 4890) == "North", "original row");
        Console.WriteLine("PASS name rows grow to 10000, discard stale tails and isolate campaigns");
    }
}
