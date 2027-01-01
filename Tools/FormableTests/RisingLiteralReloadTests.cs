using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class RisingLiteralReloadTests
{
    private const string Front = "rising:salvation_front:IND:India";
    private const string English = "National Salvation Front of India";
    private const string Russian = "Фронт национального спасения (Индия)";

    [TestSuite("--rising-literal-reload-only", Order = 3298, IncludeInDefaultRun = false,
        Description = "An active front keeps its only name across disk and network restores.")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Replay();
            Exceptions();
            Federation();
        }
        finally { Loc.Language = language; }
    }

    private static void Replay()
    {
        Loc.Language = "english";
        var live = Fixture();
        CheckFront(live, English);
        // Both readers normalise an artificial world on its first restore.
        var direct = Peer(live);
        var fingerprint = CampaignFingerprint.Of(direct);
        CheckFront(direct, English);
        Loc.Language = "russian";
        CheckFront(live, Russian);
        var host = Reload(live);
        CheckFront(host, Russian);
        Check(CampaignFingerprint.Of(host) == fingerprint, "network and disk restore the same world");
        Check(NationNaming.MigrateLegacy(host) == 0, "no second repair");
        Loc.Language = "english";
        var second = Reload(host);
        CheckFront(second, English);
        Check(CampaignFingerprint.Of(second) == fingerprint, "second save and load are stable");
        Loc.Language = "russian";
        var peer = Peer(second);
        CheckFront(peer, Russian);
        Check(CampaignFingerprint.Of(peer) == CampaignFingerprint.Of(second), "host and peer agree");
    }

    private static void CheckFront(Campaign c, string expected)
    {
        var front = c.NationByTag("I03");
        Check(front.Name == Front && front.DisplayName == expected, expected);
        Check(front.MapName == expected && string.IsNullOrEmpty(front.FoundNameBase), "no stored translation");
        Check(front.FoundNameId == "region.pk_ba_4053.name" && front.FoundNameKind == "literal", "same region");
    }

    private static void Exceptions()
    {
        Loc.Language = "english";
        Cleanup((c, _) => { c.Wars[0].Ended = true; c.Wars[0].EndedDay = c.ElapsedDays; }, "only rival still fighting");
        Cleanup((_, n) => n.NameSettledDay = 6129, "settled");
        Cleanup((_, n) => n.NameProclaimed = true, "proclaimed");
        Cleanup((_, n) => n.Government = "federation", "new government");
        Cleanup((_, n) => n.RevoltParentId = -1, "no common parent");
        Cleanup((_, n) => n.FoundNameId = "region.pk_ba.name", "known region");
        Cleanup((_, n) => n.Name = "rising:salvation_front:IND:" + Front, "nested token");
        var c = Fixture();
        var player = c.NationByTag("I03");
        player.ExplicitCampaignName = true;
        player.CustomName = "Owner: India";
        var loaded = Reload(c).NationByTag("I03");
        Check(loaded.CustomName == "Owner: India" && loaded.DisplayName == loaded.CustomName, "player's name");
    }

    private static void Cleanup(Action<Campaign, Nation> change, string label)
    {
        var c = Fixture();
        var n = c.NationByTag("I03");
        change(c, n);
        Check(NationNaming.MigrateLegacy(c) > 0 && !CountryNames.HasRisingRecipe(n.Name), label);
    }

    private static void Federation()
    {
        var c = Fixture();
        var china = c.NationByTag("I03");
        china.Name = "Chinese Federation";
        china.FoundNameKind = "culture_adj";
        china.FoundNameId = "han";
        china.FoundNameForm = china.Government = "federation";
        china.FoundNameBase = "Chinese";
        china.NameConvention = "auto";
        var back = Reload(c).NationByTag("I03");
        Check(back.DisplayName == "Chinese Federation", "federal title in English");
        Loc.Language = "russian";
        Check(back.DisplayName == "Китайская Федерация", "federal title in Russian");
    }

    private static Campaign Fixture()
    {
        var c = new Campaign(20260830, new Defines()) { ScenarioId = "rising_literal_fixture" };
        var parent = c.AddNation(new Nation { Tag = "IND", Name = "India", MapIndex = 501,
            Population = 500_000, Gdp = 10, Color = "#994466" });
        var front = c.AddNation(new Nation { Tag = "I03", MapIndex = 502, Population = 2_837_836,
            Gdp = 10, Color = "#556699", Government = "provisional_government" });
        var other = c.AddNation(new Nation { Tag = "F02", Name = "Opponent", MapIndex = 503 });
        foreach (var (index, id, label, owner) in new[] {
            (3001, "pk_ba", "Balochistan", parent), (4053, "pk_ba_4053", "Eastern Balochistan", front) })
        {
            var state = new ScenarioState { Id = id, Name = label, MapIndex = index, NationId = owner.Tag,
                NationMapIndex = owner.MapIndex, Population = owner.Population };
            state.PopulationGroups.Add(new PopulationGroup { Culture = "english", Size = state.Population });
            c.States.Add(state);
        }
        c.InvalidateStateIndex();
        DomesticCrisesTests.Day(c, 6130);
        var cells = Enumerable.Range(0, 128).Select(i => (ushort)(i % 16 < 8 ? 3001 : 4053)).ToArray();
        var owners = cells.Select(cell => (ushort)(cell == 3001 ? parent.MapIndex : front.MapIndex)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(cells, owners, 16, 8, _ => false));
        c.ConfigureSinglePlayer(parent.Id);
        front.Name = Front;
        front.FoundNameKind = "literal";
        front.FoundNameId = "region.pk_ba_4053.name";
        front.FoundNameForm = "republic";
        front.FoundedInRevolt = "discontent";
        front.SecededFromId = front.RevoltParentId = parent.Id;
        c.Wars.Add(new StrategicWar { Id = 297, StartedDay = 6050, AttackerId = parent.Id, DefenderId = front.Id });
        c.Wars.Add(new StrategicWar { Id = 298, StartedDay = 6059, AttackerId = other.Id, DefenderId = front.Id });
        return c;
    }

    private static Campaign Peer(Campaign c)
    {
        var save = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        Check(save.Success, "network load " + save.Warning);
        save.Campaign.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        return save.Campaign;
    }

    private static Campaign Reload(Campaign c)
    {
        var folder = Directory.CreateTempSubdirectory("dof-rising-literal-");
        var path = Path.Combine(folder.FullName, "front" + SaveSystem.Extension);
        try
        {
            using (var file = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite))
                SaveSystem.WriteBinary(file, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
            var save = SaveSystem.Load(folder.FullName, "front", "");
            Check(save.Success, "disk load " + save.Warning);
            save.Campaign.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
            return save.Campaign;
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Rising literal replay: " + label);
        Console.WriteLine("PASS rising literal replay: " + label);
    }
}
