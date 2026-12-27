// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;
using Kind = DealOrForce.Simulation.ScenarioHistoryDraft.LinkKind;

static partial class ScenarioBorderTests
{
    [TestSuite("--opening-partners-only", IncludeInDefaultRun = false,
        Description = "Native history links for parties founded after the country roster.")]
    public static void CheckOpeningPartners() => WithTables(root =>
    {
        var draft = Draft.Open(ScenarioLibrary.Find("2024"), root, "native_partners", nativeCopy: true);
        var late = draft.AdditionalParties().Select(p => p.Tag).ToArray();
        Check(late.Contains("GZA") && late.Contains("HMS") && !late.Contains("PSE") && late.Distinct().Count() == late.Length,
            "both a territorial actor and a movement are available to diplomacy");
        Reject(() => draft.CountryFigures("HMS"), "a movement cannot own an opening country budget");
        Reject(() => draft.AddLink("ISR", "GZA", Kind.Truce), "change the founding war at its source");
        Reject(() => draft.AddLink("GZA", "ISR", Kind.Alliance), "a founding war cannot also be an alliance");
        Reject(() => draft.AddLink("HMS", "UNDEFINED", Kind.Pact), "unknown partner remains invalid");
        var old = draft.Links("PSE", "GZA").Single(item => item.Kind == Kind.Tension);
        var row = ScenarioJsonFields.Object(draft.LinkText("PSE", "GZA", Kind.Tension, old));
        row["tension"] = 63;
        var path = draft.WriteLink("PSE", "GZA", Kind.Tension, row.ToJsonString(), old);
        Check(path.StartsWith("history/factions/") && draft.Links("GZA", "PSE").Count() == 1,
            "a live faction-file tension is updated in place");
        var support = draft.Links("IRN", "GZA").Single(link => link.Kind == Kind.Sponsor);
        Check(support.Path == path, "an existing faction war sponsor is listed");
        var dip = draft.AddLink("QAT", "HMS", Kind.Pact);
        draft.AddLink("HMS", "GZA", Kind.Embargo);
        draft.AddLink("ISL", "GZA", Kind.Access);
        draft.AddLink("GZA", "URY", Kind.Truce);
        draft.AddLink("HMS", "PSE", Kind.Tension);
        draft.AddLink("BHR", "GZA", Kind.War, "Workshop test conflict");
        draft.WriteLink("GZA","ISL",Kind.Guarantee,"""{"by":"ISL","to":["GZA","HMS","URY"]}""");
        Check(dip.StartsWith("history/diplomacy/"), "ordinary diplomacy file receives a new pact");
        draft.Save();
        var entry = Find(root, draft.Id);
        var restored = Draft.Open(entry, root, "unused");
        Check(restored.Links("HMS", "QAT").Single().Kind == Kind.Pact && restored.LinksFor("GZA").Count() >= 7,
            "links to late parties survive reopening the source");
        var c = ScenarioLibrary.Create(entry, 471);
        var island = c.NationByTag("ISL");
        var ury = c.NationByTag("URY");
        bool Guaranteed(Nation target)
        {
            var r = CampaignDiplomacy.Peek(c, island.Id, target.Id);
            return r is not null && (island.Id == r.A ? r.GuaranteeByA : r.GuaranteeByB);
        }
        Check(!Guaranteed(ury), "mixed guarantees do not apply partially before the movement exists");
        var map = Topology();
        c.AttachProvinceTopology(map);
        var hms = c.NationByTag("HMS");
        var gza = c.NationByTag("GZA");
        DiplomaticRelation Pair(Nation n, string tag) => CampaignDiplomacy.Peek(c, n.Id, c.NationByTag(tag).Id);
        Check(hms?.Movement is not null && gza is not null, "selected parties exist after attachment");
        Check(Pair(hms, "QAT")?.NonAggressionPact == true, "movement pact reaches play");
        Check(Pair(gza, "ISL")?.GrantsMilitaryAccess(island.Id) == true, "directional military access reaches play");
        Check(Pair(gza, "URY") is { Stance: DiplomaticStance.Truce, TruceUntil: 365 }, "faction truce has the full duration");
        var embargo = Pair(hms, "GZA");
        Check(embargo is not null && (embargo.A == hms.Id ? embargo.EmbargoByA : embargo.EmbargoByB),
            "an embargo between two new actors points in the right direction");
        Check(Pair(hms, "PSE")?.Tension == 25 && Pair(gza, "PSE")?.Tension == 63, "new and existing tensions are both in play");
        Check(Guaranteed(hms) && Guaranteed(gza) && Guaranteed(ury), "multi-party agreement applies to all participants");
        Check(c.Wars.Single(w => w.Name == "Workshop test conflict").Opposes(gza.Id, c.NationByTag("BHR").Id),
            "late opening war uses the actor's final country id");
        Pair(hms, "QAT").NonAggressionPact = false;
        c.AttachProvinceTopology(map);
        Check(!Pair(hms, "QAT").NonAggressionPact && c.Wars.Count(w => w.Name == "Workshop test conflict") == 1,
            "reattachment on the first day does not undo player changes");
        c.ConfigureSinglePlayer(c.NationByTag("PSE").Id);
        c.IsPaused = false;
        c.TickDay();
        Check(c.ElapsedDays == 1 && c.SimulationFault.Length == 0, "a world with faction and movement partners plays a day");
        var snap = SaveSystem.ExportNetworkSnapshot(c, "party-check");
        var mirror = SaveSystem.ImportNetworkSnapshot(snap, "party-check");
        Check(mirror.Success && CampaignFingerprint.Of(c) == CampaignFingerprint.Of(mirror.Campaign),
            "new actors and ties survive a network snapshot");
        var previous = Draft.Open(ScenarioLibrary.Find("1986"), root, "opening_eighties", nativeCopy: true);
        Check(!previous.AdditionalParties().Any(p => p.Tag is "HMS" or "GZA"), "the 1986 picker excludes 2024 actors");
    });
}
