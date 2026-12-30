// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

public static class ChronicleParticipantsTests
{
    [TestSuite("--chronicle-participants-only", IncludeInDefaultRun = false,
        Description = "Historical reintegration and organization records in the feed and country chronicle.")]
    public static void Run()
    {
        var previous = Loc.Language;
        try
        {
            var c = Sample();
            var hash = CampaignFingerprint.Of(c);
            var random = c.Random.State;
            foreach (var language in Loc.Languages)
            {
                Loc.Language = language;
                CheckRows(c, NewsFeed.TextFor);
                CheckReaders(c);
            }
            Check(CampaignFingerprint.Of(c) == hash && c.Random.State == random, "presentation changed the campaign");
            Console.WriteLine("PASS chronicle participants");
        }
        finally { Loc.Language = previous; }
    }

    private static Campaign Sample()
    {
        var c = new Campaign(539, new Defines()) { ObserverMode = true };
        c.Nations.Add(new Nation { Id = 0, MapIndex = 1, Tag = "QA0", Name = "Actor539" });
        c.Nations.Add(new Nation { Id = 1, MapIndex = 2, Tag = "QA1", Name = "Partner539" });
        c.Chronicle.Record(c, "reintegration", 0, 1, place: "Earlier539");
        c.Chronicle.Record(c, "organization_founded", 0, -1, "Society539");
        c.Chronicle.Record(c, "organization_founded", 0, 1, "Society539");
        return c;
    }

    private static void CheckRows(Campaign c, Func<Campaign, ChronicleEntry, string> render)
    {
        var rows = c.Chronicle.Entries;
        var actor = c.Nations[0].DisplayName;
        var partner = c.Nations[1].DisplayName;
        Check(render(c, rows[0]) == Loc.Format("chronicle.reintegration", actor, partner, partner, "Earlier539"),
            "use the second participant");
        Check(render(c, rows[0] with { Subject = "Authored539" }).Contains("Authored539"),
            "retain a supplied subject");
        Check(render(c, rows[0] with { TargetId = -1, TargetName = "" }).Contains("Earlier539"),
            "legacy records with only the place");
        var solo = Loc.TextIn(Loc.Language, "chronicle.organization_founded_single");
        Check(!string.IsNullOrEmpty(solo) && Loc.Placeholders(solo).SetEquals([0, 2]), "solo template slots");
        Check(render(c, rows[1]) == Loc.Format("chronicle.organization_founded_single", actor, "", "Society539"),
            "one founder");
        Check(render(c, rows[2]) == Loc.Format("chronicle.organization_founded", actor, partner, "Society539"),
            "both founders");
        Check(render(c, rows[2] with { TargetId = -1 }).Contains("Partner539"),
            "honour the recorded second name even without an id");
        CheckOptionalFields(c, render);
        Check(rows[0].Subject == "" && rows[0].Place == "Earlier539" && rows[1].Kind == "organization_founded",
            "stored event remains untouched");
    }

    private static void CheckOptionalFields(Campaign c, Func<Campaign, ChronicleEntry, string> render)
    {
        var actor = c.Nations[0].DisplayName;
        var partner = c.Nations[1].DisplayName;
        var exercise = c.Chronicle.Entries[2] with { Kind = "joint_exercises", Subject = "" };
        Check(render(c, exercise) == Loc.Format("chronicle.joint_exercises_only", actor, partner),
            "no common rival");
        Check(render(c, exercise with { Subject = "Rival539" }).Contains("Rival539"), "name the common rival");
        var notice = c.Chronicle.Entries[1] with { Kind = "era_choice", Subject = "Title539" };
        Check(render(c, notice) == Loc.Format("chronicle.era_choice_notice", actor, "", "Title539"),
            "public event announcement has no response");
        Check(render(c, notice with { Place = "Choice539", Public = false }).Contains("Choice539"),
            "the selected response stays in the private record");
    }

    private static void CheckReaders(Campaign world)
    {
        var news = NewsFeed.Lines(world).ToArray();
        var journal = CampaignChronicle.Read(world, world.Nations[0]);
        Check(news.Length == 3 && journal.Count == 3, "three public records");
        foreach (var line in news)
        {
            var stored = world.Chronicle.Entries.Single(e => e.Sequence == line.Sequence);
            var entry = journal.Single(e => e.Sequence == line.Sequence);
            Check(line.Kind == stored.Kind && entry.Kind == stored.Kind, "kind is stable");
            Check(entry.Text.Contains(line.Text, StringComparison.Ordinal), "readers agree");
        }
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException($"chronicle participants ({Loc.Language}): {detail}");
    }
}
