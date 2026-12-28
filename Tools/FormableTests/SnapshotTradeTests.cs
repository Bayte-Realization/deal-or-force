// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioMapDraft;

internal static class SnapshotTradeTests
{
    private const int Today = 415;
    private const int Signed = 30;

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL snapshot trade: " + detail);
        Console.WriteLine("PASS snapshot trade: " + detail);
    }

    private static void Reject(Action action, string detail)
    {
        try { action(); }
        catch (InvalidDataException) { Check(true, detail); return; }
        Check(false, detail);
    }

    [TestSuite("--snapshot-trade-only", IncludeInDefaultRun = false,
        Description = "Edit a live snapshot agreement, preserve its delivery record and reload both importer directions.")]
    public static void Run()
    {
        var world = Fixture(out var first, out var second);
        var fingerprint = CampaignFingerprint.Of(world);
        var draft = Open(world, first, second);
        var before = draft.ReadSnapshotPair(first.Tag, second.Tag);
        var view = draft.ReadSnapshotTrade(before);
        Check(view.Today == Today && view.SignedDay == Signed && view.EndsDay == Signed + 365 * 3 && view.Supplier == first.Tag,
            "reads the snapshot clock, signature, deadline and supplier");
        Check(view.Terms.First.Cut == .75f && view.Terms.Second.Cut == .25f &&
            view.Terms.First.Goods.SequenceEqual(new[] { "Oil" }), "higher id can be the first importer");
        CheckInvalid(draft, before, view.Terms);
        draft.EditSnapshotPair(before, before.Terms, view.Terms with { First = new(.5f, ["Oil"]) });
        var cutOnly = draft.ReadSnapshotPair(first.Tag, second.Tag);
        var original = ScenarioJsonFields.Object(before.Json);
        original["Trade"]["CutB"] = .5;
        Check(JsonNode.DeepEquals(original, ScenarioJsonFields.Object(cutOnly.Json)),
            "a tariff revision preserves every timestamp and all unrelated fields");
        draft.Undo();
        var adjusted = view.Terms with { Years = 5, First = new(.5f, ["Food", "Coal"]) };
        draft.EditSnapshotPair(before, before.Terms, adjusted);
        var revised = draft.ReadSnapshotPair(first.Tag, second.Tag);
        var expected = ScenarioJsonFields.Object(before.Json);
        expected["Trade"]["Years"] = 5;
        expected["Trade"]["EndsDay"] = Signed + 365 * 5;
        expected["Trade"]["CutB"] = .5;
        expected["Trade"]["GoodsB"] = new JsonArray("Food", "Coal");
        Check(JsonNode.DeepEquals(expected, ScenarioJsonFields.Object(revised.Json)),
            "only one importer's two fields and the term changed, retaining all mod data, loans and delivery counters");
        Check(view.EndFor(5) == Signed + 365 * 5 && view.EndFor(0) == -1, "deadline follows the original signature");
        Reject(() => draft.EditSnapshotPair(before, before.Terms, view.Terms), "an old trade window cannot overwrite a revision");
        draft.Undo();
        Check(!draft.Dirty && draft.ReadSnapshotPair(first.Tag, second.Tag) == before, "one undo restores the exact source");
        draft.Redo();
        Check(draft.ReadSnapshotPair(first.Tag, second.Tag) == revised, "one redo restores the complete agreement");
        CheckReopen(draft, revised);
        CheckNewDeal(draft);
        Check(CampaignFingerprint.Of(world) == fingerprint, "the running campaign is not edited");
    }

    private static Campaign Fixture(out Nation first, out Nation second)
    {
        var world = Campaign.CreateBootstrap(278);
        var owner = world.NationByTag("KOR");
        var state = world.States.First(s => s.NationMapIndex == owner.MapIndex);
        world.AttachProvinceTopology(ProvinceTopology.Build(Enumerable.Repeat((ushort)state.MapIndex, 512).ToArray(),
            Enumerable.Repeat((ushort)owner.MapIndex, 512).ToArray(), 32, 16, _ => false));
        world.Armies.Clear();
        first = world.NationByTag("PAK");
        second = world.NationByTag("IND");
        if (first.Id < second.Id) (first, second) = (second, first);
        var pair = CampaignDiplomacy.Get(world, first.Id, second.Id);
        pair.EmbargoByA = pair.EmbargoByB = false;
        AgreementSystem.Sign(world, pair, AgreementKind.TradeAgreement, new TradeTerms
        {
            Years = 3, CutA = .25f, CutB = .75f, GoodsA = ["Coal", "Food"], GoodsB = ["Oil"],
            GuarantorId = first.Id, GuaranteeGood = "Oil", GuaranteeShare = .25f
        });
        pair.Trade.GoodsA = ["Food", "Coal"];
        pair.Trade.SignedDay = Signed;
        pair.Trade.EndsDay = Signed + 365 * 3;
        pair.Trade.Delivered = .63f;
        pair.Trade.ShortWeeks = 1;
        pair.Trade.GuarantorShortWeeks = 2;
        pair.Trade.RenewalOfferedDay = 203;
        pair.LastActionDay = 380;
        pair.LoanLender = second.Id;
        pair.LoanOutstanding = .65f;
        pair.LoanWeekly = .03f;
        return world;
    }

    private static Draft Open(Campaign world, Nation first, Nation second)
    {
        const string id = "trade_snapshot";
        var root = ScenarioJsonFields.Object(SaveSystem.ExportScenarioJson(world, id));
        root["ElapsedDays"] = Today;
        var key = (((long)second.Id << 32) | (uint)first.Id).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var row = root["Relations"][key];
        row["foreign_extension"] = "untouched";
        row["Trade"]["custom"] = ScenarioJsonFields.Object("""{"notes":["keep",7],"cost":1.2300000}""");
        return new Draft(root.ToJsonString(), world.ProvinceMap.ProvinceCount, id);
    }

    private static void CheckInvalid(Draft draft, Draft.SavedPair pair, Draft.TradeEdit terms)
    {
        void Invalid(Draft.TradeEdit value, string reason) => Reject(() => draft.EditSnapshotPair(pair, pair.Terms, value), reason);
        Invalid(terms with { Years = 1 }, "cannot shorten a live agreement into the past");
        Invalid(terms with { Years = -1 }, "duration must be from the catalogue");
        Invalid(terms with { First = new(.37f, []) }, "does not round a custom cut behind the author's back");
        Invalid(terms with { Second = new(.5f, ["Oil", "not-a-good"]) }, "unknown basket entry cannot disappear silently");
        Invalid(terms with { Second = new(.5f, ["Oil", "oil"]) }, "duplicate goods rejected");
        Invalid(terms with { First = new(float.NaN, []) }, "non-finite cut rejected");
        Reject(() => draft.EditSnapshotPair(pair, pair.Terms with { Stance = DiplomaticStance.AtWar }, terms),
            "trade edits cannot create a war");
        foreach (var first in new[] { true, false })
        {
            var next = first ? pair.Terms with { First = pair.Terms.First with { Embargo = true } }
                : pair.Terms with { Second = pair.Terms.Second with { Embargo = true } };
            Reject(() => draft.EditSnapshotPair(pair, next, terms), "embargo and trade conflict for importer " + (first ? 1 : 2));
        }
        var raw = ScenarioJsonFields.Object(pair.Json);
        raw["Trade"]["CutA"] = .37;
        Reject(() => draft.EditSnapshotPair(pair, raw.ToJsonString()), "JSON cannot bypass the tariff step");
        raw["Trade"]["CutA"] = .25;
        raw["Trade"]["GoodsA"] = new JsonArray("Oil", "not-a-good");
        Reject(() => draft.EditSnapshotPair(pair, raw.ToJsonString()), "JSON cannot bypass goods validation");
        raw = ScenarioJsonFields.Object(pair.Json);
        raw["Trade"]["cutA"] = .75;
        Reject(() => draft.EditSnapshotPair(pair, raw.ToJsonString()), "conflicting property aliases cannot shadow a tariff");
        raw = ScenarioJsonFields.Object(pair.Json);
        raw["Trade"]["custom"]["note"] = "editor";
        draft.EditSnapshotPair(pair, raw.ToJsonString());
        var saved = ScenarioJsonFields.Object(draft.ReadSnapshotPair(pair.First, pair.Second).Json);
        Check(JsonNode.DeepEquals(saved["Trade"], raw["Trade"]), "advanced editing keeps valid custom trade extensions");
        draft.Undo();
        draft.SetNeutralStart(true);
        Reject(() => draft.EditSnapshotPair(pair, pair.Terms, terms with { Years = 5 }), "neutral start cannot hide trade edits");
        draft.Undo();
        Check(!draft.Dirty && pair == draft.ReadSnapshotPair(pair.First, pair.Second), "refusals preserve all original fields");
    }

    private static void CheckReopen(Draft draft, Draft.SavedPair revised)
    {
        var path = Path.Combine(Path.GetTempPath(), "dof-trade-" + Guid.NewGuid().ToString("N"));
        try
        {
            draft.Save(path, "Snapshot tariff test");
            var entry = ScenarioLibrary.Discover([], Path.Combine(path, "scenarios")).Single(s => s.Id == draft.Id);
            var copy = Draft.OpenForEditing(entry, draft.ProvinceCount, path, "unused");
            Check(!copy.Dirty && copy.ReadSnapshotPair(revised.First, revised.Second) == revised,
                "the complete pair JSON survives a save and reopen");
            var swapped = copy.ReadSnapshotPair(revised.Second, revised.First);
            var trade = copy.ReadSnapshotTrade(swapped);
            Check(trade.Terms.First.Cut == .25f && trade.Terms.Second.Cut == .5f && trade.Supplier == revised.First,
                "reversing the picker preserves the real importer and supplier");
            copy.EditSnapshotPair(swapped, swapped.Terms with { Tension = 16.25f },
                trade.Terms with { Years = 0, First = new(.75f, []), Second = new(.25f, ["Oil"]) });
            copy.Save(path);
            var again = Draft.OpenForEditing(entry, draft.ProvinceCount, path, "unused");
            var final = again.ReadSnapshotPair(revised.First, revised.Second);
            Check(final.Terms.Tension == 16.25f && again.ReadSnapshotTrade(final).EndsDay == -1,
                "one action can store pair settings and remove the deadline");
            var live = ScenarioLibrary.Create(entry, 679, draft.ProvinceCount);
            var a = live.NationByTag(revised.First).Id;
            var b = live.NationByTag(revised.Second).Id;
            var relation = CampaignDiplomacy.Peek(live, a, b);
            var actual = relation.Trade;
            Check(relation.TradeAgreement && actual.CutFor(a, b, Commodity.Oil) == .25f &&
                actual.CutFor(a, b, Commodity.Food) == 0 && actual.CutFor(b, a, Commodity.Food) == .75f &&
                actual.CutFor(b, a, Commodity.Oil) == .75f, "actual import costs use the right goods in both directions");
            Check(actual.SignedDay == Signed && actual.Delivered == .63f && actual.ShortWeeks == 1 &&
                actual.GuarantorShortWeeks == 2 && actual.GuarantorId == a && actual.GuaranteeShare == .25f &&
                actual.RenewalOfferedDay == 203 && relation.LastActionDay == 380 && relation.LoanOutstanding == .65f,
                "editing does not sign again, reset performance or alter an unrelated loan");
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    private static void CheckNewDeal(Draft draft)
    {
        var blank = draft.ReadSnapshotPair("CPV", "URY");
        var spec = TradeTermsCatalog.Spec;
        var step = spec.CutStep;
        try
        {
            spec.CutStep = .3f;
            var defaults = draft.ReadSnapshotTrade(blank).Terms;
            Check(defaults.First.Cut == .6f && defaults.Second.Cut == .6f,
                "new agreement defaults follow a modded catalogue step");
        }
        finally { spec.CutStep = step; }
        Reject(() => draft.EditSnapshotPair(blank, blank.Terms with { Trade = true },
            new Draft.TradeEdit(2, new(0, []), new(0, []))), "a new trade deal must do something");
        Check(draft.ReadSnapshotPair("CPV", "URY") == blank, "failed creation leaves no phantom relationship");
        var custom = new Draft.TradeEdit(2, new(1, ["Oil"]), new(.25f, []));
        draft.EditSnapshotPair(blank, blank.Terms with { Trade = true, Pact = true }, custom);
        var added = draft.ReadSnapshotPair("URY", "CPV");
        var trade = draft.ReadSnapshotTrade(added);
        Check(added.Terms.Trade && added.Terms.Pact && trade.SignedDay == Today &&
            trade.EndsDay == Today + 730 && trade.Terms.Second.Cut == 1 && trade.Terms.First.Cut == .25f,
            "a newly signed deal starts today with both requested halves");
        draft.Undo();
        Check(draft.ReadSnapshotPair("CPV", "URY") == blank, "one undo removes the new deal and pact together");
    }
}
