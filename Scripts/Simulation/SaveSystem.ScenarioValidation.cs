// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    private static void ValidateScenarioPayload(CampaignSave p, int expected)
    {
        if (!p.HasControlLayer() || !p.HasOwnershipLayer() || (expected > 0 && p.ProvinceCount != expected))
            throw new InvalidDataException(Loc.Get("Scenario requires a complete political layer for the current map."));
        if (!HistoricalDate.TryCreate(p.Date.Year, p.Date.Month, p.Date.Day, out _) || p.Date.Hour is < 0 or > 23)
            throw new InvalidDataException(Loc.Get("editor.snapshot.calendar"));
        var owners = ScenarioOwners(p);
        var states = ScenarioStates(p, owners);
        ValidateArmies(p);
        ValidateTerritories(p);
        ValidateProvinceLinks(p, owners, states);
    }

    private static InvalidDataException InvalidRow(string field, object value) =>
        new(Loc.Format("editor.snapshot.invalid_row", field, value ?? "null"));

    // NationById indexes the array directly. MapIndex belongs to a separate namespace
    // where zero denotes unclaimed ground. Checking each row once also avoids a
    // complete scan of the nation table for each army in a large scenario.
    private static HashSet<int> ScenarioOwners(CampaignSave p)
    {
        if (p.Nations is null) throw InvalidRow("Nations", null);
        if ((uint)p.PlayerId >= (uint)p.Nations.Count)
            throw InvalidRow("PlayerId", p.PlayerId);
        var owners = new HashSet<int>(p.Nations.Count + 1) { 0 };
        var tags = new HashSet<string>(p.Nations.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < p.Nations.Count; i++)
        {
            var n = p.Nations[i] ?? throw InvalidRow($"Nations[{i}]", null);
            if (n.Id != i) throw InvalidRow($"Nations[{i}].Id", n.Id);
            if (n.MapIndex is <= 0 or > ushort.MaxValue || !owners.Add(n.MapIndex))
                throw InvalidRow($"Nations[{i}].MapIndex", n.MapIndex);
            if (string.IsNullOrWhiteSpace(n.Tag) || !tags.Add(n.Tag))
                throw InvalidRow($"Nations[{i}].Tag", n.Tag);
        }
        return owners;
    }

    private static HashSet<int> ScenarioStates(CampaignSave p, HashSet<int> owners)
    {
        if (p.States is null) throw InvalidRow("States", null);
        var indices = new HashSet<int>(p.States.Count + 1) { 0 };
        var names = new HashSet<string>(p.States.Count, StringComparer.Ordinal);
        for (int i = 0; i < p.States.Count; i++)
        {
            var s = p.States[i] ?? throw InvalidRow($"States[{i}]", null);
            if (string.IsNullOrWhiteSpace(s.Id) || !names.Add(s.Id)) throw InvalidRow($"States[{i}].Id", s.Id);
            if (s.MapIndex is <= 0 or > ushort.MaxValue || !indices.Add(s.MapIndex))
                throw InvalidRow($"States[{i}].MapIndex", s.MapIndex);
            if (!owners.Contains(s.NationMapIndex)) throw InvalidRow($"States[{i}].NationMapIndex", s.NationMapIndex);
        }
        return indices;
    }

    private static void ValidateArmies(CampaignSave p)
    {
        if (p.Armies is null) throw InvalidRow("Armies", null);
        var ids = new HashSet<int>(p.Armies.Count);
        for (int i = 0; i < p.Armies.Count; i++)
        {
            var a = p.Armies[i] ?? throw InvalidRow($"Armies[{i}]", null);
            if (!ids.Add(a.Id)) throw InvalidRow($"Armies[{i}].Id", a.Id);
            if ((uint)a.NationId >= (uint)p.Nations.Count) throw InvalidRow($"Armies[{i}].NationId", a.NationId);
            if ((uint)a.ProvinceId > (uint)p.ProvinceCount) throw InvalidRow($"Armies[{i}].ProvinceId", a.ProvinceId);
        }
    }

    private static void ValidateTerritories(CampaignSave p)
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tag, territory) in p.ScenarioTerritories)
        {
            if (string.IsNullOrWhiteSpace(tag) || !tags.Add(tag)) throw InvalidRow("ScenarioTerritories", tag);
            foreach (var province in territory)
                if (province <= 0 || province > p.ProvinceCount) throw InvalidRow($"ScenarioTerritories.{tag}", province);
        }
    }

    private static void ValidateProvinceLinks(CampaignSave p, HashSet<int> owners, HashSet<int> states)
    {
        for (int i = 0; i <= p.ProvinceCount; i++)
        {
            if (!owners.Contains(p.ProvinceOwner[i])) throw InvalidRow($"ProvinceOwner[{i}]", p.ProvinceOwner[i]);
            if (!owners.Contains(p.ProvinceController[i])) throw InvalidRow($"ProvinceController[{i}]", p.ProvinceController[i]);
            if (!states.Contains(p.ProvinceState[i])) throw InvalidRow($"ProvinceState[{i}]", p.ProvinceState[i]);
        }
    }

    internal sealed partial class CampaignSave
    {
        internal bool HasControlLayer() => FormatVersion == SaveSystem.FormatVersion && MapDataVersion == SaveSystem.MapDataVersion &&
            ProvinceCount > 0 && ProvinceController?.Length == ProvinceCount + 1 && ProvinceOccupation?.Length == ProvinceCount + 1;

        internal bool HasOwnershipLayer() =>
            ProvinceOwner?.Length == ProvinceCount + 1 && ProvinceState?.Length == ProvinceCount + 1;
    }
}
