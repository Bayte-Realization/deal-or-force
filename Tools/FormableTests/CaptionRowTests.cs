// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class CaptionRowTests
{
    [TestSuite("--caption-rows-only", IncludeInDefaultRun = false,
        Description = "A07 immutable country rows preserve separate titles, labels and deconstruction")]
    public static void Run()
    {
        static NationSnapshot Row(string display, string map) =>
            new(1, 2, "AX1", display, map, "#fcd012", true, false, false, false, 1, 1, 1, 1);
        static void Check(bool success, string detail)
        {
            if (!success) throw new InvalidOperationException(detail);
        }
        foreach (var first in new string[] { null, "", "Name", "Other" })
            foreach (var second in new string[] { null, "", "Name", "Other" })
            {
                var old = Row(first, second);
                var (_, _, _, seenTitle, seenMap, _, _, _, _, _, _, _, _, _) = old;
                Check(seenTitle == first && seenMap == second && old.AtlasLabel is null, "constructor and deconstruction");
                Check((old with { DisplayName = second }) == Row(second, second), "independent title");
                Check((old with { MapName = first }) == Row(first, first), "independent map name");
                var labeled = old with { AtlasLabel = "Short" };
                Check(labeled.DisplayName == first && labeled.MapName == second && labeled != old, "independent short name");
                Check((labeled with { AtlasLabel = null }) == old, "label removal");
                Check((labeled with { MapName = null }).DisplayName == first, "null map");
                Check((labeled with { DisplayName = null }).MapName == second, "null title");
            }
        Console.WriteLine("PASS 112 country row checks, including old and labeled copies");
    }
}
