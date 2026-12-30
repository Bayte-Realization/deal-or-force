// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

public static class PendingEventHeadingTests
{
    private static readonly JsonSerializerOptions Rows = new() { IncludeFields = true };
    private const string Culture = "{0} proposes one country for one people";

    [TestSuite("--event-headings-only", IncludeInDefaultRun = false,
        Description = "Pending request headings in the open window and the folded reminder across language changes.")]
    public static void Run()
    {
        var startingLanguage = Loc.Language;
        try
        {
            foreach (var (key, options) in Requests()) CheckSwitch(key, options);
            CheckNames();
            CheckAuthoredTitle();
            CheckAmbiguity();
            Console.WriteLine("PASS event headings: five requests, open and folded, actor identity, unverified saves and mod text");
        }
        finally { Loc.Language = startingLanguage; }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("event headings: " + detail);
    }

    private static Campaign World()
    {
        Loc.Language = "english";
        var world = new Campaign(7, new Defines());
        world.Nations.Add(new Nation { Id = 0, MapIndex = 1, Tag = "FRA", Name = "France" });
        world.Nations.Add(new Nation { Id = 1, MapIndex = 2, Tag = "ITA", Name = "Italy" });
        return world;
    }

    private static CampaignEventOption[] CultureChoices() =>
    [
        new() { Title = "Become one country", CultureUnionFounderId = 0 },
        new() { Title = "Remain two countries" }
    ];

    private static IEnumerable<(string Key, CampaignEventOption[] Options)> Requests()
    {
        yield return (Culture, CultureChoices());
        yield return ("Unification Proposal from {0}",
        [
            new() { Title = "Agree to national unification", ShardConsolidateFounderId = 0 },
            new() { Title = "Remain an independent state" }
        ]);
        yield return ("{0} proposes to integrate us",
        [
            new() { Title = "Consent to integration", IntegrationOverlordId = 0 },
            new() { Title = "Keep our own government" }
        ]);
        yield return ("{0} asks to answer to us",
        [
            new() { Title = "Take them under our wing", SubjectionRequesterId = 0 },
            new() { Title = "Decline the request" }
        ]);
        yield return ("{0} has declared independence",
        [
            new() { Title = "Recognise the new border", SecessionChoice = "recognise", SecessionTargetId = 0 },
            new() { Title = "Refuse to recognise it", SecessionChoice = "dispute", SecessionTargetId = 0 },
            new() { Title = "Send the army", SecessionChoice = "fight", SecessionTargetId = 0 }
        ]);
    }

    private static PendingCampaignEvent Add(Campaign world, string key, CampaignEventOption[] choices)
    {
        var item = new PendingCampaignEvent
        {
            Id = 17, NationId = 1, Options = choices,
            Title = Loc.Format(key, world.NationById(0).DisplayName), Description = "Original body"
        };
        world.PendingEvents.Add(item);
        return item;
    }

    private static void CheckSwitch(string key, CampaignEventOption[] choices)
    {
        var world = World();
        var item = Add(world, key, choices);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(item, Rows);
        var hash = CampaignFingerprint.Of(world);
        var random = world.Random.State;
        var heading = new PendingEventHeading();
        Check(heading.Read(world, item) == item.Title, "original title");
        foreach (var language in new[] { "russian", "french", "hindi" })
        {
            Loc.Language = language;
            var expected = Loc.Format(key, world.NationById(0).DisplayName);
            var action = Loc.Format(Plural.Key("event.fold.due", 2), 2);
            Check(expected != item.Title, "fixture needs a different translation");
            Check(heading.Reminder(world, item, action) == action + "\n" + expected, "folded " + language);
            Check(heading.Read(world, item) == expected, "reopened " + language);
            Check(CampaignFingerprint.Of(world) == hash && world.Random.State == random, "world unchanged");
        }
        Check(bytes.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(item, Rows)), "saved event row unchanged");
        var restored = JsonSerializer.Deserialize<PendingCampaignEvent>(bytes, Rows);
        Check(heading.Read(world, restored) == item.Title, "no binding for a different object with the same id");
        Loc.Language = "english";
        Check(heading.Read(world, restored) == item.Title, "verified old row");
        Loc.Language = "russian";
        Check(heading.Read(world, restored) == Loc.Format(key, world.NationById(0).DisplayName), "verified row can switch");
        heading.Clear();
        Check(heading.Read(world, restored) == item.Title, "closing drops the binding");
    }

    private static void CheckNames()
    {
        var world = World();
        var actor = world.NationById(0);
        actor.CustomName = "Alex {0} · Алекс";
        actor.ExplicitCampaignName = true;
        var item = Add(world, Culture, CultureChoices());
        var heading = new PendingEventHeading();
        heading.Read(world, item);
        Loc.Language = "russian";
        Check(heading.Read(world, item) == Loc.Format(Culture, actor.CustomName), "a personal name is an argument");
        actor.CustomName = "Another name";
        Check(heading.Read(world, item) == item.Title, "renamed actor cannot change history");
        actor.CustomName = "Alex {0} · Алекс";
        Loc.Language = "english";
        heading.Read(world, item);
        Loc.Language = "russian";
        world.Nations[0] = new Nation { Id = 0, Tag = "FRA", Name = "France", CustomName = actor.CustomName, ExplicitCampaignName = true };
        Check(heading.Read(world, item) == item.Title, "replaced actor with the same name and id");
    }

    private static void CheckAuthoredTitle()
    {
        var world = World();
        var item = Add(world, Culture, CultureChoices());
        var heading = new PendingEventHeading();
        heading.Read(world, item);
        item.Title = "A mod author chose this title";
        Loc.Language = "french";
        Check(heading.Read(world, item) == item.Title, "custom title");
        item.Title = "event.fold.hide";
        Check(heading.Read(world, item) == Loc.Get(item.Title), "catalogue key has precedence");
        item.Title = "Line one\r\nLine two";
        Check(heading.Reminder(world, item, "Action") == "Action\nLine one Line two", "one-line reminder title");
        Check(heading.Read(world, item) == item.Title, "multiline title kept for the open window");
    }

    private static void CheckAmbiguity()
    {
        var world = World();
        var other = new Nation { Id = 2, MapIndex = 3, Tag = "ZZZ", CustomName = "France", ExplicitCampaignName = true };
        world.Nations.Add(other);
        var item = Add(world, Culture, CultureChoices());
        var heading = new PendingEventHeading();
        heading.Read(world, item);
        Loc.Language = "russian";
        Check(heading.Read(world, item) != Loc.Format(Culture, other.DisplayName), "resolve by id despite equal names");
        item.Options[0] = new CampaignEventOption { Title = "Become one country", CultureUnionFounderId = 0, IntegrationOverlordId = 2 };
        Check(heading.Read(world, item) == item.Title, "conflicting metadata");
        item.Options[0] = new CampaignEventOption { Title = "Become one country", CultureUnionFounderId = 99 };
        Check(heading.Read(world, item) == item.Title, "missing actor");
    }
}
