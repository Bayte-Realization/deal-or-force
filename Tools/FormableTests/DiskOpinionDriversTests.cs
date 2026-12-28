// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class DiskOpinionDriversTests
{
    private const string Probe = "test_deferred_opinion_7219";

    [TestSuite("--disk-opinion-drivers-only", Order = 3459, IncludeInDefaultRun = false,
        Description = "A loaded opinion is immediately usable before anyone opens its explanation.")]
    public static void Run()
    {
        var language = Loc.Language;
        Check(OpinionCatalog.Find(Probe) is null, "modifier fixture collides");
        try
        {
            CheckWorld(false);
            CheckWorld(true);
        }
        finally
        {
            Merge("""{"remove":true}""");
            Loc.Language = language;
        }
    }

    private static void Merge(string body)
    {
        using var mod = JsonDocument.Parse("{\"" + Probe + "\":" + body + "}");
        OpinionCatalog.Merge(mod.RootElement, null);
    }

    private static void CheckWorld(bool observer)
    {
        Loc.Language = "english";
        Merge("""{"opinion":17,"name":"Custom reason"}""");
        var c = new Campaign(7219, new Defines()) { ScenarioId = "opinion_preview" };
        const int width = 32, height = 8;
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        foreach (var tag in new[] { "ONE", "TWO", "THR", "FOU" })
        {
            var id = c.Nations.Count;
            var nation = c.AddNation(new Nation { Tag = tag, Name = tag, MapIndex = 501 + id,
                Population = 200000, Gdp = 10, Treasury = 10, CapitalStateMapIndex = 3001 + id });
            var state = new ScenarioState { Id = "region_" + tag, MapIndex = 3001 + id,
                NationId = tag, NationMapIndex = nation.MapIndex, Population = nation.Population };
            state.PopulationGroups.Add(new PopulationGroup { Culture = "testish", Size = state.Population });
            c.States.Add(state);
        }
        for (int i = 0; i < states.Length; i++)
        {
            int n = i % width / 8;
            owners[i] = (ushort)c.Nations[n].MapIndex;
            states[i] = (ushort)c.States[n].MapIndex;
        }
        c.InvalidateStateIndex();
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, height, _ => false));
        if (observer) { c.ObserverMode = true; c.SetPlayer(-1); }
        else c.ConfigureSinglePlayer(0);
        SovereignFinance.NormalizeAccounts(c);
        var active = CampaignDiplomacy.Get(c, 0, 1);
        active.Opinion = -71;
        active.Reasons.Add(new OpinionReason { Id = "shared_border", Scale = .75f });
        active.Reasons.Add(new OpinionReason { Id = Probe });
        var foreign = CampaignDiplomacy.Get(c, 2, 3);
        foreign.Opinion = 73;
        OpinionSystem.Explain(c, active);
        OpinionSystem.Explain(c, foreign);

        var root = Directory.CreateTempSubdirectory("dof-disk-opinion-");
        var path = Path.Combine(root.FullName, "opinion" + SaveSystem.Extension);
        try
        {
            var payload = SaveSystem.CampaignSave.Capture(c, "");
            using (var stream = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite))
                SaveSystem.WriteBinary(stream, payload, null, SaveContainer.BrotliCodec, 1);
            var result = SaveSystem.Load(root.FullName, "opinion", "");
            Check(result.Success, result.Warning);
            var back = result.Campaign;
            back.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
            Check(observer ? back.Player is null : back.Player?.Id == 0, "seat");
            var first = CampaignDiplomacy.Peek(back, 0, 1);
            var second = CampaignDiplomacy.Peek(back, 2, 3);
            Check(first?.Opinion == -71 && second?.Opinion == 73, "loaded score");
            Check(!second.OpinionDrivers.HasEntries && !first.OpinionDrivers.HasEntries, "eagerly built on disk load");
            var before = CampaignFingerprint.Of(back);
            var seed = back.Random.State;
            var entries = first.OpinionDrivers.Entries;
            OpinionSystem.Explain(back, first);
            var initial = entries.ToArray();
            Check(initial.Length > 0 && first.OpinionDrivers.Total == first.Opinion &&
                !second.OpinionDrivers.HasEntries, "opening a panel touched another pair");
            OpinionSystem.Explain(back, first);
            Check(entries.SequenceEqual(initial), "duplicate rows after second visit");
            Loc.Language = "russian";
            Merge("""{"opinion":11,"name":"Вторая причина"}""");
            OpinionSystem.Explain(back, first);
            Check(entries.Any(e => e.Source == "Вторая причина" && e.Value == 11) &&
                entries.Any(e => e.Source == Loc.Get("aaa.ui.opinion_clamped")), "stale mod or language");
            initial = entries.ToArray();
            OpinionSystem.Explain(back, second);
            Check(second.OpinionDrivers.HasEntries && second.OpinionDrivers.Total == second.Opinion &&
                entries.SequenceEqual(initial), "second opinion overwrote the first");
            Check(before == CampaignFingerprint.Of(back) && seed == back.Random.State, "opening a panel changed the world");
            var draft = SaveSystem.ExportScenarioJson(back, "opinion_preview");
            var preview = SaveSystem.PreviewScenarioJson(draft, "opinion_preview", back.ProvinceMap.ProvinceCount);
            var pair = CampaignDiplomacy.Peek(preview, 0, 1);
            Check(pair?.Opinion == first.Opinion && pair.OpinionDrivers.Entries.Any(e => e.Source == "Вторая причина"),
                "the editor did not recover the modifier");
            Check(!ReferenceEquals(pair.OpinionDrivers, first.OpinionDrivers), "shared preview with live campaign");
            Console.WriteLine($"PASS disk opinion drivers observer={observer}");
        }
        finally
        {
            File.Delete(path);
            root.Delete();
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("Disk opinion drivers: " + detail);
    }
}
