// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>Stock monetary minima for three one-off services in early campaign units.</summary>
internal static class HistoricalServiceFees
{
    // $1,000 in the same billion-dollar units. The existing GDP shares determine
    // the price above it. Keep this denomination as the campaign advances.
    private const float EarlyMinimum = .000001f;
    private const float LegacyMinimum = .05f;

    // Apply before scenario patches, mods and pins. Their explicit settings win,
    // including an authored choice of exactly $50m.
    internal static void Open(Campaign c)
    {
        if (!HistoricalMarkets.UsesHistoricalUnits(c)) return;
        var d = c.Defines;
        if (d.CapitalMoveCostFloor == LegacyMinimum) d.CapitalMoveCostFloor = EarlyMinimum;
        if (d.RulerCabinetAppointmentCostFloor == LegacyMinimum) d.RulerCabinetAppointmentCostFloor = EarlyMinimum;
        if (d.IntelNetworkMinimumCost == LegacyMinimum) d.IntelNetworkMinimumCost = EarlyMinimum;
    }

    // Disk migration only. The caller has verified the saved and active package lists.
    // Unknown origins, scenario copies and partially revised schedules keep their values.
    internal static void Restore(Campaign c, string fingerprint)
    {
        if (!StockWorld(c) || !LegacySchedule(c.Defines)) return;
        if (!c.ModState.IsEmpty || !EmptyLayers(fingerprint, ScenarioHistory.LoadingRoots)) return;
        if (c.DefinesLayerState is { Pins.Count: > 0 } or { ScenarioPatches.Count: > 0 }) return;
        Open(c);
    }

    private static bool StockWorld(Campaign c) =>
        c is { OwnWorld: true, ScenarioId: "1619" or "1854", ScenarioMeta.TotalConversion: false } &&
        c.HistoryFolder == c.ScenarioId && string.IsNullOrEmpty(c.InheritedIdentity);

    private static bool LegacySchedule(Defines d) => d is
    {
        CapitalMoveCostFloor: LegacyMinimum, CapitalMoveCostShare: .0015f,
        RulerCabinetAppointmentCostFloor: LegacyMinimum, RulerCabinetAppointmentCostShare: .002f,
        IntelNetworkMinimumCost: LegacyMinimum, IntelNetworkCostShare: .0008f
    };

    private static bool EmptyLayers(string fingerprint, IReadOnlyList<string> roots)
    {
        if (string.IsNullOrEmpty(fingerprint)) return roots.Count == 0;
        if (roots.Count != fingerprint.Split(';').Length) return false;
        try { return roots.All(ManifestOnly); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // An enabled empty editor package is common. Do not depend on its name.
    // A data directory, patch, script or unrecognised layout is enough to abstain.
    private static bool ManifestOnly(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return false;
        using var entries = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
        return entries.MoveNext() && Path.GetFileName(entries.Current) == "manifest.json" && !entries.MoveNext();
    }

    internal static string Shortage(float price, float cash) =>
        Loc.Format("Costs {0}; treasury holds {1}.", Fmt.ContractMoney(price), Fmt.ContractMoney(cash));
}
