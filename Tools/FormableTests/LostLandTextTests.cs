// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

public static class LostLandTextTests
{
    private const int Day = 6059;
    private const int Target = 460;
    private const int Area = 4053;
    private const string Recipe = "rising:salvation_front:IND:India";
    private const string English = "National Salvation Front of India";
    private const string Russian = "Фронт национального спасения (Индия)";
    private const string Count = "2,755,490";
    private static readonly JsonSerializerOptions Rows = new() { IncludeFields = true };

    [TestSuite("--lost-land-language-only", IncludeInDefaultRun = false,
        Description = "Lost-land text, stored civil-war fronts, changed populations, reload and language changes.")]
    public static void Run()
    {
        string start = Loc.Language;
        try
        {
            Loc.Language = "english";
            var c = World();
            var fresh = LostLands.Question(Day, 0, c.States[1], c.Nations[Target]);
            Check(fresh.Description.Contains(English) && fresh.Options[0].Consequence.Contains(English), "fresh front");
            Check(fresh.ExpiresDay == 6119 && fresh.Id == -6_059_001, "original 60-day window and id");
            var old = Legacy(fresh);
            c.States[1].Population = 2_837_836;
            CheckSwitch(c, fresh);
            var fingerprint = CampaignFingerprint.Of(c);
            CheckSwitch(c, old);
            Check(CampaignFingerprint.Of(c) == fingerprint, "new and old issue text give identical fingerprints");
            CheckOtherSource(c, old);
            CheckUnloaded(c, old);
            CheckReusedId(c, fresh, old);
            CheckUnrelated(c);
            Console.WriteLine("PASS lost-land text: issue, legacy, RU/EN, alerts, reminder, reload, identity and counts");
        }
        finally { Loc.Language = start; }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("lost-land text: " + detail);
    }

    private static Campaign World()
    {
        var c = new Campaign(7, new Defines());
        for (var i = 0; i < Target; i++)
            c.Nations.Add(new Nation { Id = i, MapIndex = i + 1, Tag = "T" + i, Name = "Fixture " + i });
        c.Nations.Add(new Nation { Id = Target, MapIndex = Target + 1, Tag = "I03", Name = Recipe });
        c.States.Add(new ScenarioState { Name = "Balochistan", Id = "pk_ba", MapIndex = 42 });
        c.States.Add(new ScenarioState { Name = "Eastern Balochistan", Id = "pk_ba_4053",
            MapIndex = Area, ParentMapIndex = 42, NationMapIndex = Target + 1, NationId = "I03", Population = 2_755_490 });
        return c;
    }

    private static PendingCampaignEvent Reload(PendingCampaignEvent item) =>
        JsonSerializer.Deserialize<PendingCampaignEvent>(JsonSerializer.SerializeToUtf8Bytes(item, Rows), Rows);

    private static PendingCampaignEvent Legacy(PendingCampaignEvent item)
    {
        var copy = Reload(item);
        // The pre-fix issuer wrote the exact actor field twice, in different contexts.
        copy.Description = copy.Description.Replace(English, Recipe, StringComparison.Ordinal);
        var take = copy.Options[0];
        copy.Options[0] = new CampaignEventOption
        {
            Title = take.Title, Effect = take.Effect, DeclareWarOn = Target, WarGoalStateMapIndex = Area,
            Consequence = take.Consequence.Replace(English, Recipe, StringComparison.Ordinal)
        };
        return copy;
    }

    private static void CheckSwitch(Campaign c, PendingCampaignEvent item)
    {
        c.PendingEvents.Clear();
        c.PendingEvents.Add(item);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(item, Rows);
        var fingerprint = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        foreach (var language in new[] { "english", "russian", "hindi", "turkish", "english" })
        {
            Loc.Language = language;
            var expected = ExpectedFront();
            CheckCard(c, item, expected);
            CheckCard(c, Reload(item), expected);
        }
        Check(bytes.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(item, Rows)), "view changed the save row");
        Check(CampaignFingerprint.Of(c) == fingerprint && c.Random.State == rng, "view changed world or random state");
        Check(item.Options[0].DeclareWarOn == Target && item.Options[0].WarGoalStateMapIndex == Area &&
            item.Options[2].RenouncesClaimOn == Area, "mechanical target");
    }

    private static string ExpectedFront() => Loc.Language switch
    {
        "english" => English, "russian" => Russian,
        _ => Loc.Format("rising.salvation_front", Loc.Get("country.IND.name"))
    };

    private static void CheckOtherSource(Campaign world, PendingCampaignEvent old)
    {
        Loc.Language = "russian";
        var saved = Reload(old);
        var area = world.States[1].DisplayName;
        saved.Title = Loc.Format("{0} is still ours", area);
        saved.Description = Loc.Format("{0} was ours, and {1} holds it - {2} people, on ground every map of ours still draws inside the border. " +
            "We are stronger than they are now. The cabinet wants to know what this country means to do about it.", area, Recipe, Count);
        var first = saved.Options[0];
        saved.Options[0] = new CampaignEventOption { Title = Loc.Get("Take it back"), Effect = first.Effect,
            DeclareWarOn = Target, WarGoalStateMapIndex = Area,
            Consequence = Loc.Format("War with {0}, declared over {1} as a reconquest.", Recipe, area) };
        saved.Options[1] = new CampaignEventOption { Title = Loc.Get("Not yet"),
            Consequence = Loc.Get("The claim stands. The question will come back.") };
        saved.Options[2] = new CampaignEventOption { Title = Loc.Get("Let it go"), RenouncesClaimOn = Area,
            Consequence = Loc.Format("{0} stops being ours to claim - for good. The country is calmer for it.", area) };
        CheckCard(world, saved, Russian);
        Loc.Language = "english";
        CheckCard(world, Reload(saved), English);
    }

    private static void CheckCard(Campaign c, PendingCampaignEvent item, string front)
    {
        var view = LostLandText.Read(c, item);
        Check(view != null, "lost question on reload");
        var place = RegionNames.DisplayName(c, c.States[1]);
        Check(view.Title == Loc.Format("{0} is still ours", place), "region");
        var residents = 2_755_490L.ToString("N0", Loc.Culture);
        Check(view.Description.Contains(front) && view.Description.Contains(residents), "original holder and residents");
        Check(!view.Description.Contains("rising:") && !view.War.Contains("rising:"), "internal name exposed");
        Check(view.War == Loc.Format("event.lost_land.reconquest", front, place), "war");
        if (Loc.Language == "russian")
            Check(view.Description.Contains("Нынешний владелец — " + Russian) &&
                view.War.Contains("Противник — " + Russian), "declension-free Russian targets");
        Check(Loc.Get(view.Choice(0).Title) == Loc.Get("Take it back") && view.Choice(0).Consequence == view.War, "choice");
        Check(new PendingEventHeading().Reminder(c, item, "open") == "open\n" + view.Title, "folded");
        var alert = CampaignAlerts.EventAlert(c, item);
        Check(alert.Title == view.Title && alert.Summary == view.Description, "alert");
        Check(LostLandText.StoryFor(c, item) == view.Description, "inbox");
    }

    private static void CheckUnloaded(Campaign c, PendingCampaignEvent old)
    {
        var saved = Reload(old);
        var attack = saved.Options[0];
        saved.Options[0] = new CampaignEventOption { Title = "unloaded fixture", DeclareWarOn = Target,
            WarGoalStateMapIndex = Area, Consequence = attack.Consequence };
        var before = Loc.LoadedNameTables().Length;
        var view = LostLandText.Read(c, saved);
        Check(view != null && view.Description == saved.Description.Replace(Recipe, English), "local actor substitution");
        Check(view.War == attack.Consequence.Replace(Recipe, English) && view.Choice(0).Title == "unloaded fixture", "original choice");
        Check(Loc.LoadedNameTables().Length == before, "loaded another language");
        saved.Description += Recipe;
        Check(LostLandText.Read(c, saved) == null, "ambiguous repeated name");
        saved.Description = old.Description;
        var nation = c.Nations[Target];
        c.Nations[Target] = new Nation { Id = Target, Name = "rising:salvation_front:IND:Ind" };
        Check(LostLandText.Read(c, saved) == null, "prefix is not a full actor");
        c.Nations[Target] = nation;
    }

    private static void CheckReusedId(Campaign c, PendingCampaignEvent fresh, PendingCampaignEvent old)
    {
        Loc.Language = "russian";
        c.Nations[Target] = new Nation { Id = Target, Tag = "I03", Name = "Other: government" };
        c.States[1].Name = "Other: region";
        c.States[1].Id = "changed";
        CheckOriginal(c, fresh, English);
        CheckOriginal(c, old, Russian);
        c.Nations.RemoveAt(Target);
        CheckOriginal(c, fresh, English);
        CheckOriginal(c, old, Russian);
    }

    private static void CheckOriginal(Campaign c, PendingCampaignEvent item, string name)
    {
        var view = LostLandText.Read(c, Reload(item));
        Check(view.Description.Contains(name) && view.War.Contains(name), "replaced actor changed the record");
        Check(view.Description.Contains("Eastern Balochistan") && !view.Description.Contains("Other:"), "replaced land");
    }

    private static void CheckUnrelated(Campaign c)
    {
        var actor = new Nation { Id = 1, Tag = "ALT", Name = "Alliance: rising: not a recipe" };
        var item = LostLands.Question(Day, 0, c.States[1], actor);
        Check(LostLandText.Read(c, item).War.Contains(actor.Name), "colon in a name");
        var written = Reload(item);
        written.Description = "Scenario: leave this line alone";
        Check(LostLandText.Read(c, written) == null, "authored body");
        written = Reload(item);
        written.EraEventId = "mod.claim";
        Check(LostLandText.Read(c, written) == null, "authored event");
        written = Reload(item);
        written.Id--;
        Check(LostLandText.Read(c, written) == null, "similar options are insufficient");
    }
}
