using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

static partial class ScenarioWorkshopTests
{
    [TestSuite("--scenario-ties-only", IncludeInDefaultRun = false,
        Description = "Change real diplomatic rows, launch the bookmark and reopen a campaign with these treaties.")]
    public static void RunTies()
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-ties-" + Guid.NewGuid().ToString("N"));
        var restore = ScenarioHistory.Capture();
        var content = ScenarioContent.Folders;
        var layer = ModOverlayPolicy.ScenarioLayer;
        try
        {
            var modern = ScenarioLibrary.Discover([], null, includeUnlisted: true).Single(s => s.Id == "2024");
            var d = ScenarioHistoryDraft.Open(modern, root, "treaties", nativeCopy: true);
            EditExistingRows(d);
            NewTreaties(d);
            var path = d.Save();
            Check(!File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "world.json")), "no shadow world file");
            var entry = Find(root, d.Id);
            var reopened = ScenarioHistoryDraft.Open(entry, root, "unused");
            Check(!reopened.Dirty && reopened.Links("ISL", "URY").Any(l => l.Kind == Kind.Trade), "new treaty visible on reopen");
            var world = ScenarioLibrary.Create(entry, 778);
            InspectBookmarks(world);
            var saves = Path.Combine(root, "saves");
            if (!ScenarioWorldCheck.AttachMap(world, out var why)) throw new InvalidOperationException(why);
            world.ConfigureSinglePlayer(world.NationByTag("ISL").Id);
            world.IsPaused = false;
            world.TickDay();
            var stamp = CampaignFingerprint.Of(world);
            SaveSystem.Save(saves, "ties", world, "");
            ScenarioHistory.UseBase();
            var restoreGame = ScenarioHistory.ReadWithRoots([root], () => SaveSystem.Load(saves, "ties", ""));
            Check(restoreGame.Success && CampaignFingerprint.Of(restoreGame.Campaign) == stamp,
                "terms survive a played day and a direct disk reload · " + restoreGame.Warning);
        }
        finally
        {
            restore();
            ScenarioContent.Use(content);
            ModOverlayPolicy.SetScenarioLayer(layer);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void EditExistingRows(ScenarioHistoryDraft d)
    {
        var first = d.Links("PAK", "IND").Single(l => l.Kind == Kind.Rivalry);
        var saved = d.Text(first.Path);
        var raw = d.LinkText("PAK", "IND", Kind.Rivalry, first);
        var patch = ScenarioJsonFields.Set(raw, new JsonObject { ["opinion"] = -27 });
        d.WriteLink("PAK", "IND", Kind.Rivalry, patch, first);
        Check(d.Text(first.Path) == saved.Replace(raw, patch), "only the requested row changed, even for the reverse pair");
        Refuses(() => d.DeleteLink(first), "a stale index cannot remove another author's row");
        var active = d.Links("IND", "PAK").Single(l => l.Kind == Kind.Rivalry);
        Refuses(() => d.WriteLink("IND", "PAK", Kind.Rivalry, patch.Replace("-27", "15"), active),
            "positive rivalry weight would silently become zero");
        Check(d.Text(first.Path) == saved.Replace(raw, patch), "invalid change is atomic");
        var tension = d.Links("PRK", "KOR").Single(l => l.Kind == Kind.Tension);
        var pair = d.LinkText("PRK", "KOR", Kind.Tension, tension);
        d.WriteLink("PRK", "KOR", Kind.Tension, ScenarioJsonFields.Set(pair, new JsonObject
        {
            ["structural"] = 40, ["tension"] = 52, ["grievance"] = new JsonArray(5, 33)
        }), tension);
        var alliance = d.Links("USA", "CAN").Single(l => l.Kind == Kind.Alliance);
        Refuses(() => d.DeleteLink(alliance), "group removal needs an explicit whole-group decision");
        var members = d.LinkText("USA", "CAN", Kind.Alliance, alliance);
        d.WriteLink("USA", "CAN", Kind.Alliance, ScenarioJsonFields.Set(members, new JsonObject { ["name"] = "Workshop league" }), alliance);
        Check(!d.Links("JPN", "KOR").Any(l => l.Kind == Kind.Guarantee), "a shared guarantor is not a mutual guarantee");
        var guarantee = d.LinksFor("KOR").Single(l => l.Kind == Kind.Guarantee && l.Partner("KOR") == "USA");
        Refuses(() => d.RemoveMember(guarantee, "USA"), "the guarantor cannot be removed as a recipient");
        d.RemoveMember(guarantee, "KOR");
        Check(!d.Links("KOR", "USA").Any(l => l.Kind == Kind.Guarantee) &&
            d.Links("USA", "JPN").Any(l => l.Kind == Kind.Guarantee), "one recipient leaves while the rest retain protection");
        Refuses(() => d.RemoveMember(guarantee, "JPN"), "old membership list cannot delete a second recipient");
        var war = d.Links("RUS", "UKR").Single(l => l.Kind == Kind.War);
        var original = d.LinkText("RUS", "UKR", Kind.War, war);
        d.WriteLink("RUS", "UKR", Kind.War, ScenarioJsonFields.Set(original, new JsonObject { ["name"] = "Edited conflict" }), war);
        Refuses(() => d.AddLink("UKR", "RUS", Kind.Truce), "cannot put a simultaneous truce over a live war");
    }

    private static void NewTreaties(ScenarioHistoryDraft d)
    {
        d.WriteLink("URY", "ISL", Kind.Trade,
            """{"between":["URY","ISL"],"years":2,"cuts":[0.25,0.75],"goods_first":["Steel"],"goods_second":["Oil"]}""");
        d.WriteLink("ISL", "URY", Kind.Truce, """{"between":["ISL","URY"],"days":143}""");
        d.AddLink("ISL", "URY", Kind.Access);
        d.AddLink("BHR", "ISL", Kind.Embargo);
        d.AddLink("ISL", "BHR", Kind.Embargo);
        Check(d.Links("BHR", "ISL").Count(l => l.Kind == Kind.Embargo) == 2, "reciprocal measures are distinct");
        Refuses(() => d.RemoveLink("BHR", "ISL", Kind.Embargo), "ambiguous removal must select a row");
        d.DeleteLink(d.Links("BHR", "ISL").Single(l => l.Kind == Kind.Embargo && l.Row["by"].ToString() == "ISL"));
        Refuses(() => d.WriteLink("ISL", "URY", Kind.Truce, """{"between":["URY","ISL"],"days":0}"""),
            "invalid truce rejected");
        Refuses(() => d.WriteLink("ISL", "ARM", Kind.Trade, """{"between":["ISL","ARM"],"cuts":[0.23,1]}"""),
            "nonexistent tariff step rejected");
        Refuses(() => d.AddLink("URY", "ISL", Kind.Embargo), "a simultaneous embargo cannot supersede a trade contract");
        Refuses(() => d.WriteLink("BHR", "BLZ", Kind.Subject, """{"subject":"BLZ","overlord":"BHR","type":"unknown_type"}"""),
            "unknown subject type is rejected");
        var warnings = new System.Collections.Generic.List<string>();
        var world = new Campaign(1);
        world.AddNation(new Nation { Tag = "A", MapIndex = 1 });
        world.AddNation(new Nation { Tag = "B", MapIndex = 2 });
        HistoryDataLoader.ApplyDiplomacy(world, """{"trade_agreements":[{"between":["A","B"],"years":-123}]}""", warnings);
        Check(warnings.Count == 1 && world.Relations.Count == 0, "bad terms create no phantom relation");
        HistoryDataLoader.ApplyDiplomacy(world, """{"friendships":[{"between":["A","B"],"opinion":0}]}""", warnings);
        Check(world.Relations.Count == 0, "a zero friendship is neutral, never a full bonus");
        HistoryDataLoader.ApplyDiplomacy(world, """{"rivalries":[{"between":["A","B"],"opinion":-90}]}""", warnings);
        var tie = world.Relations.Values.Single();
        Check(OpinionSystem.Has(tie, "historic_rivalry"), "a non-zero rivalry is remembered");
        HistoryDataLoader.ApplyDiplomacy(world, """{"rivalries":[{"between":["A","B"],"opinion":0}]}""", warnings);
        Check(!OpinionSystem.Has(tie, "historic_rivalry") && tie.Stance != DiplomaticStance.Rival,
            "zero clears the earlier historical rivalry in a later layer");
    }

    private static void InspectBookmarks(Campaign world)
    {
        int Id(string tag) => world.NationByTag(tag).Id;
        DiplomaticRelation Tie(string a, string b) => CampaignDiplomacy.Peek(world, Id(a), Id(b));
        Check(world.Wars.Count(w => w.Name == "Edited conflict") == 1 && world.Organizations.Any(o => o.Name == "Workshop league"),
            "existing war and group names reach the engine");
        var rival = Tie("IND", "PAK");
        Check(rival.Reasons.Any(r => r.Id == "historic_rivalry" && Math.Abs(r.Scale - .6f) < .001f),
            "opinion magnitude is interpreted in points");
        var tension = Tie("KOR", "PRK");
        Check(tension.StructuralTension == 40 && tension.Tension == 52 &&
              (tension.A == Id("KOR") ? tension.GrievanceA : tension.GrievanceB) == 5 &&
              (tension.A == Id("KOR") ? tension.GrievanceB : tension.GrievanceA) == 33, "both directions of a grievance survive");
        var pact = Tie("ISL", "URY");
        Check(!Tie("USA", "KOR").GuaranteedBy(Id("USA")) && Tie("USA", "JPN").GuaranteedBy(Id("USA")),
            "only the selected country lost the guarantee in play");
        Check(pact.TruceUntil == 143 && pact.GrantsMilitaryAccess(Id("ISL")) && !pact.GrantsMilitaryAccess(Id("URY")),
            "time-limited truce and one-way passage");
        Check(Tie("BHR", "ISL").EmbargoBy(Id("BHR")) && !Tie("BHR", "ISL").EmbargoBy(Id("ISL")), "only the intended embargo remains");
        var terms = pact.Trade;
        Check(pact.TradeAgreement && terms.Years == 2 && terms.EndsDay == 730 &&
            (pact.A == Id("URY") ? terms.CutA : terms.CutB) == .25f && (pact.A == Id("URY") ? terms.CutB : terms.CutA) == .75f &&
            (pact.A == Id("URY") ? terms.GoodsA : terms.GoodsB).SequenceEqual(["Steel"]) &&
            (pact.A == Id("URY") ? terms.GoodsB : terms.GoodsA).SequenceEqual(["Oil"]), "tariffs and baskets preserve the written order");
    }
}
