using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class SubjectIntegrationNewsTests
{
    [TestSuite("--subject-integration-news-only", Order = 2702,
        Description = "A completed integration names both countries once and keeps their historical identities on reload.")]
    public static void Run()
    {
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            Exercise(completedProgramme: false);
            Exercise(completedProgramme: true);
        }
        finally { Loc.Language = language; }
    }

    private static void Exercise(bool completedProgramme)
    {
        var c = new Campaign(713) { ScenarioId = "integration_news", Date = new GameDate(2035, 11, 14) };
        var name = completedProgramme ? "Odia Republic" : "Odisha";
        var senior = new Nation { Tag = "ODI", Name = name, MapIndex = 901, Population = 900_000, Gdp = 20f };
        var local = new Nation { Tag = "OIA", Name = "Odisha", MapIndex = 902, Population = 40_000, Gdp = 1f };
        c.AddNation(senior);
        c.AddNation(local);
        c.ConfigureSinglePlayer(senior.Id);
        var regions = new ushort[12];
        var owners = new ushort[12];
        foreach (var n in c.Nations)
        {
            regions[5 + n.Id] = (ushort)(n.Id + 1);
            owners[5 + n.Id] = (ushort)n.MapIndex;
            c.States.Add(new ScenarioState { Id = "reg" + n.Id, Name = n.Name, MapIndex = n.Id + 1,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = n.Population });
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(regions, owners, 4, 3, _ => false));
        Check(SubjectSystem.Subjugate(c, senior, local, "protectorate", out var why), "fixture " + why);
        var action = SubjectInteractionKind.CompleteAnnexation;
        bool Complete() => SubjectInteractions.Execute(c, senior, local, action, out _);
        bool IsNotice(ChronicleEntry entry) => entry.Kind == "subject_integrated";
        Check(!Complete() && !c.Chronicle.Entries.Any(IsNotice), "an early refusal creates no notice");
        if (completedProgramme)
        {
            local.SubjectIntegrating = true;
            local.SubjectIntegrationProgress = 1f;
        }
        else local.SubjectSinceDay = c.ElapsedDays - SubjectCatalog.Of(local.SubjectType).AnnexAfterDays;
        Check(Complete() && c.Fallen.Contains(local.Id) && !c.HasOwnedLand(local) && !local.IsSubject,
            completedProgramme ? "completion of an integration programme" : "completion by years of service");
        Check(!Complete() && c.Chronicle.Entries.Count(IsNotice) == 1, "an expired order cannot duplicate a notice");
        var row = c.Chronicle.Entries.Single(IsNotice);
        Check(row.ActorId == senior.Id && row.TargetId == local.Id && row.Day == c.ElapsedDays &&
              row.Date.Equals(c.Date) && row.Public, "both ids and the date of the transfer");
        string Read(Campaign world, Nation who) =>
            CampaignChronicle.Read(world, who).Single(line => line.Kind == row.Kind).Text;
        var fingerprint = CampaignFingerprint.Of(c);
        Loc.Language = "english";
        var english = Read(c, senior);
        Check(english.Contains(row.Date.Display()) && english.Contains($"Odisha (OIA) is now part of {name} (ODI)") &&
              Read(c, local) == english && NewsFeed.Lines(c).Count(line => line.Kind == row.Kind) == 1,
            "both histories and the public feed distinguish the parties, even with the same name");
        Loc.Language = "russian";
        var russian = Read(c, local);
        var recipient = completedProgramme ? "Республика Одия" : "Одиша";
        Check(russian.Contains(row.Date.Display()) && russian.Contains("«Одиша» (OIA)") &&
              russian.Contains($"«{recipient}» (ODI)") && russian.Contains("Интеграция завершена") &&
              !russian.Contains("Odisha") && !russian.Contains("Odia Republic") && !russian.Contains("chronicle."),
            "historical names in Russian");
        Check(CampaignFingerprint.Of(c) == fingerprint, "reading either translation is passive");
        c.Chronicle.Restore(c.Chronicle.Entries.Where(e => !IsNotice(e)).ToArray());
        Check(CampaignFingerprint.Of(c) == fingerprint, "the notice does not contribute to simulation state");
        c.Chronicle.Restore(c.Chronicle.Entries.Append(row).ToArray());
        var folder = Directory.CreateTempSubdirectory("dof-subject-news-");
        try
        {
            SaveSystem.Save(folder.FullName, "integration", c, "");
            var loaded = SaveSystem.Load(folder.FullName, "integration", "", c.ProvinceMap.ProvinceCount);
            var resumed = loaded.Campaign ?? throw new InvalidDataException(loaded.Warning);
            var successor = resumed.NationById(senior.Id);
            var absorbed = resumed.NationById(local.Id);
            Check(resumed.Chronicle.Entries.Single(IsNotice) == row && Read(resumed, successor) == russian,
                "the ordinary save retains the same dated notice");
            successor.Name = "Later government";
            absorbed.Name = "Later movement";
            Check(Read(resumed, successor) == russian, "the stored names still translate after renaming");
            Loc.Language = "english";
            Check(Read(resumed, absorbed) == english, "later names cannot rewrite the transfer");
        }
        finally { folder.Delete(true); }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("subject integration: " + detail);
        Console.WriteLine("PASS subject integration: " + detail);
    }
}
