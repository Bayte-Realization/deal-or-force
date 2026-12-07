using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DealOrForce.Simulation;

/// <summary>
/// How countries join and are taken, made consistent on 7 December 2026: a union by consent moves the
/// whole country, a merger moves one player's seat and not every player's, a peace carries the share of
/// debt that goes with the ground and is remembered, a vote takes only the ground held, every war ends
/// after five years, and the computer may ask a person for the whole country on the odds a person asks it.
/// </summary>
public static class AnnexationRulesTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL annexation rules: " + text);
        _passed++;
        Console.WriteLine("PASS annexation rules: " + text);
    }

    static string Repo => Path.GetFullPath(Path.Combine(GameDataLoader.DataFolder(), ".."));

    [TestSuite("--annexation-rules-only", Order = 2916, IncludeInDefaultRun = true,
        Description = "Unions move whole countries, seats move one at a time, peace carries debt and memory")]
    public static void Run()
    {
        _passed = 0;
        Seats();
        CultureUnionMovesEverything();
        SubjectTermJoinsByConsent();
        PeaceCarriesDebtAndMemory();
        VoteTakesHeldGround();
        EveryWarEndsAfterFiveYears();
        ComputerAsksPersonForWholeCountry();
        SubjectsFollowTheirOverlord();
        Sources();
        Console.WriteLine("annexation rules: " + _passed + " checks");
    }

    /// <summary>The 2024 world on the real map.</summary>
    static Campaign World()
    {
        // A fresh map for every campaign: a transfer writes the map's owners, and a shared one carried
        // one test's border changes into the next.
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why))
            throw new Exception("FAIL annexation rules: the world map: " + why);
        var c = Campaign.CreateBootstrap(20261207);
        c.AttachProvinceTopology(map);
        return c;
    }

    static Nation Tag(Campaign c, string tag) =>
        c.NationByTag(tag) ?? throw new Exception("FAIL annexation rules: no " + tag + " in the bootstrap world");

    static void Seats()
    {
        var c = World();
        var (a, b, x, y) = (Tag(c, "FRA"), Tag(c, "DEU"), Tag(c, "POL"), Tag(c, "ITA"));
        c.ConfigureSinglePlayer(a.Id);
        c.AddHumanSeat(b.Id);
        c.HandSeatOver(b.Id, x.Id);
        Check(c.HumanSeats.SequenceEqual(new[] { a.Id, x.Id }) && a.IsHuman && x.IsHuman && !b.IsHuman && c.Player == a,
            "two seats: the joining country's seat moves to the country it joined, the other player's stays");
        c.HandSeatOver(x.Id, a.Id);
        Check(c.HumanSeats.SequenceEqual(new[] { a.Id }) && !x.IsHuman && a.IsHuman,
            "a seat that joins a country somebody already plays goes away");
        c.HandSeatOver(a.Id, y.Id);
        Check(c.HumanSeats.SequenceEqual(new[] { y.Id }) && c.Player == y && !a.IsHuman,
            "one seat: a single-player game continues as the country it joined");
    }

    static void CultureUnionMovesEverything()
    {
        var c = World();
        var parent = Tag(c, "POL");
        var region = c.StatesOf(parent).Where(s => s.MapIndex != parent.CapitalStateMapIndex && s.Population > 0)
            .OrderBy(s => s.Population).First();
        var born = Dismantlement.Apply(c, parent, new[] { region.MapIndex }, voluntary: true);
        Check(born is not null, "a Polish region released as a country of its own");
        if (born is null) return;
        foreach (var relation in new[] { CampaignDiplomacy.Get(c, parent.Id, born.Id) })
        {
            relation.Stance = DiplomaticStance.Friendly;
            relation.TruceUntil = 0;
            relation.Opinion = 80f;
        }
        parent.Stability = born.Stability = 0.8f;
        SovereignFinance.NormalizeAccounts(c, parent);
        SovereignFinance.NormalizeAccounts(c, born);
        born.Treasury = 7f;
        born.PublicDebt = 3f;
        var army = c.Armies.FirstOrDefault(a => a.NationId == parent.Id);
        if (army is not null) army.NationId = born.Id;
        var (treasury, debt) = (parent.Treasury, parent.PublicDebt);
        var refusal = CultureUnion.Refusal(c, parent, born);
        Check(refusal.Length == 0, "the two kindred neighbours may unite (" + refusal + ")");
        Check(CultureUnion.Unite(c, parent, born), "the culture union is concluded");
        Check(c.Fallen.Contains(born.Id), "the smaller country is gone");
        Check(parent.Treasury >= treasury + 6.99f && born.Treasury == 0f, $"its treasury joined ({treasury:0.##} -> {parent.Treasury:0.##})");
        Check(parent.PublicDebt >= debt + 2.99f && born.PublicDebt == 0f, $"its debt joined ({debt:0.##} -> {parent.PublicDebt:0.##})");
        Check(army is null || army.NationId == parent.Id, "its army joined");
    }

    static void SubjectTermJoinsByConsent()
    {
        var c = World();
        var (overlord, subject) = (Tag(c, "RUS"), Tag(c, "BLR"));
        Check(SubjectSystem.Subjugate(c, overlord, subject, "puppet", out var bound), "Belarus made a puppet (" + bound + ")");
        subject.SubjectSinceDay = c.ElapsedDays - 10000;
        subject.LibertyDesire = 0f;
        var armies = c.Armies.Where(a => a.NationId == subject.Id).ToList();
        var notoriety = overlord.Notoriety;
        Check(SubjectSystem.Annex(c, overlord, subject, out var refusal), "the puppet is taken in at the end of its term (" + refusal + ")");
        Check(armies.All(a => a.NationId == overlord.Id), $"its {armies.Count} armies joined the overlord");
        Check(overlord.Notoriety <= notoriety + 0.001f, $"no infamy for taking in a content subject ({notoriety:0.##} -> {overlord.Notoriety:0.##})");
        Check(c.Fallen.Contains(subject.Id), "the subject is counted among the fallen at once, not left to found a government in exile");
    }

    static void PeaceCarriesDebtAndMemory()
    {
        var c = World();
        var (owner, taker) = (Tag(c, "FRA"), Tag(c, "DEU"));
        SovereignFinance.NormalizeAccounts(c, owner);
        SovereignFinance.NormalizeAccounts(c, taker);
        owner.PublicDebt = 100f;
        var region = c.StatesOf(owner).Where(s => s.MapIndex != owner.CapitalStateMapIndex && s.Population > 0)
            .OrderByDescending(s => s.Population).First();
        var map = c.ProvinceMap;
        var provinces = Enumerable.Range(1, map.ProvinceCount)
            .Where(p => map.ProvinceToState[p] == region.MapIndex && map.ProvinceToNation[p] == owner.MapIndex && !map.IsWater(p)).ToList();
        var people = c.StatesOf(owner).Sum(s => (double)s.Population);
        var (ownerDebt, takerDebt) = (owner.PublicDebt, taker.PublicDebt);
        var before = PeaceTransfers.Before(c, provinces);
        StatePartition.Annex(c, provinces, taker);
        PeaceTransfers.After(c, before, taker);
        var share = (float)(1.0 - c.StatesOf(owner).Sum(s => (double)s.Population) / people);
        Check(share > 0.001f && share < 0.5f, $"a peace takes one French region ({share:P1} of its people)");
        if (c.FeatureEnabled("public_debt"))
        {
            var moved = ownerDebt - owner.PublicDebt;
            Check(MathF.Abs(moved - ownerDebt * share) < 0.01f, $"the taker carries that share of the debt ({moved:0.##} of {ownerDebt:0.##})");
            Check(MathF.Abs(taker.PublicDebt - takerDebt - moved) < 0.01f, "and the taker's debt grows by as much");
        }
        Check(OpinionSystem.Has(CampaignDiplomacy.Get(c, owner.Id, taker.Id), "took_our_land"),
            "the loss is remembered as a reason (took_our_land), so it outlasts the next settle of opinion");
    }

    static void VoteTakesHeldGround()
    {
        var c = World();
        var (holder, owner) = (Tag(c, "RUS"), Tag(c, "UKR"));
        var map = c.ProvinceMap;
        ScenarioState region = null;
        List<int> provinces = null;
        foreach (var state in c.StatesOf(owner).Where(s => s.MapIndex != owner.CapitalStateMapIndex))
        {
            var list = Enumerable.Range(1, map.ProvinceCount)
                .Where(p => map.ProvinceToState[p] == state.MapIndex && map.ProvinceToNation[p] == owner.MapIndex && !map.IsWater(p)).ToList();
            if (list.Count >= 4) { region = state; provinces = list; break; }
        }
        Check(region is not null, "a Ukrainian region of four provinces or more");
        if (region is null) return;
        var held = provinces.Take(provinces.Count / 2 + 1).ToList();
        var free = provinces.Skip(held.Count).ToList();
        foreach (var p in held) c.SetProvinceController(p, (ushort)holder.MapIndex);
        foreach (var p in free) c.SetProvinceController(p, (ushort)owner.MapIndex);
        region.HeldById = holder.Id;
        region.HeldSinceDay = c.ElapsedDays - c.Defines.HeldReferendumDays - 30;
        Check(HeldRegions.ReferendumRefusal(c, holder, region).Length == 0 || !c.Defines.HeldRegionsWorkForHolder,
            "after the same 180 days a player waits, the vote may be held");
        if (!c.Defines.HeldRegionsWorkForHolder) return;
        Check(HeldRegions.HoldReferendum(c, holder, region, out var result), "the vote is held (" + result + ")");
        Check(held.All(p => map.ProvinceToNation[p] == holder.MapIndex), $"the {held.Count} held provinces change hands");
        Check(free.All(p => map.ProvinceToNation[p] == owner.MapIndex), $"the {free.Count} provinces the holder never took stay with their owner");
    }

    static void EveryWarEndsAfterFiveYears()
    {
        var c = World();
        var (rus, ukr) = (Tag(c, "RUS"), Tag(c, "UKR"));
        c.ConfigureSinglePlayer(ukr.Id);
        var war = Warfare.LiveWars(c).FirstOrDefault(w => !w.Ended && w.Involves(rus.Id) && w.Involves(ukr.Id));
        Check(war is not null, "the war Russia and Ukraine start in");
        if (war is null) return;
        war.StartedDay = c.ElapsedDays - c.Defines.PeaceForcedEndDays - 1;
        war.PendingOfferFromId = -1;
        Check(WarWeariness.PlayedByAnyone(c, war), "a person plays a country in it");
        Check(WarWeariness.ExhaustionPeaceDue(c, war), "past five years it is ended like any war of computers");
        Check(WarWeariness.Weariness(c, war) >= 100f, "and either side accepts any peace by then");
        war.StartedDay = c.ElapsedDays - c.Defines.PeaceForcedEndDays + 100;
        Check(!WarWeariness.ExhaustionPeaceDue(c, war), "not before five years");
    }

    static void ComputerAsksPersonForWholeCountry()
    {
        var c = World();
        var rus = Tag(c, "RUS");
        Nation target = null;
        foreach (var tag in new[] { "GEO", "ARM", "MNG", "EST", "LVA", "MDA", "KGZ", "TJK", "AZE", "KAZ" })
        {
            var candidate = c.NationByTag(tag);
            if (candidate is null) continue;
            var assessment = Ultimatum.Assess(c, rus, candidate, new Ultimatum.Demand { Annex = true });
            if (assessment.Valid && assessment.Response == Ultimatum.Answer.Yield) { target = candidate; break; }
        }
        Check(target is not null, "a small neighbour of Russia that a computer would hand over whole");
        if (target is null) return;
        c.ConfigureSinglePlayer(target.Id);
        var method = typeof(AiStatecraft).GetMethod("TryAnnexUltimatum", BindingFlags.NonPublic | BindingFlags.Static);
        Check(method is not null, "the computer's whole-country ultimatum");
        var sent = (bool)method.Invoke(null, new object[] { c, rus, target, "ultimatum_test" });
        Check(sent && c.UltimatumPapers.Any(p => p.FromId == rus.Id && p.ToId == target.Id && p.Annex && p.Pending),
            $"the same demand is put to the person playing {target.Tag}, who answers it from the desk");
        Check(!c.Fallen.Contains(target.Id), "nothing is taken before the person answers");
    }

    static void SubjectsFollowTheirOverlord()
    {
        var c = World();
        var union = FormableNations.Find("nordic_union");
        Check(union is not null && union.SubjectIntegration, "the Nordic union takes subjects in");
        if (union is null) return;
        var (swe, nor, isl, fin) = (Tag(c, "SWE"), Tag(c, "NOR"), Tag(c, "ISL"), Tag(c, "FIN"));
        Check(SubjectSystem.Subjugate(c, nor, isl, "puppet", out var a) && SubjectSystem.Subjugate(c, swe, fin, "puppet", out var b),
            "Iceland made Norway's puppet, Finland Sweden's");
        isl.LibertyDesire = 0.45f;
        fin.LibertyDesire = 0.45f;
        Check(!PeacefulFormation.Participates(c, swe, isl, union), "while Norway has not signed, its puppet does not join");
        nor.DecisionAvailableDay[PeacefulFormation.ConsentKey(swe.Id, union.Id)] = c.ElapsedDays + 730;
        Check(PeacefulFormation.Participates(c, swe, nor, union), "Norway has signed the accession treaty");
        Check(PeacefulFormation.Participates(c, swe, isl, union), "so its puppet goes in with it, unasked (liberty 45 %)");
        Check(PeacefulFormation.Participates(c, swe, fin, union), "the founder's own puppet goes in at 45 % liberty (it needed under 25 %)");
        isl.LibertyDesire = 0.65f;
        Check(!PeacefulFormation.Participates(c, swe, isl, union), "a puppet ready to rise for its independence stays out");
        isl.LibertyDesire = 0.10f;
        c.ConfigureSinglePlayer(isl.Id);
        Check(!PeacefulFormation.Participates(c, swe, isl, union), "a person's puppet answers for itself and is not carried in");
    }

    static void Sources()
    {
        var subjects = File.ReadAllText(Path.Combine(Repo, "Scripts", "Simulation", "SubjectCore.cs"));
        Check(subjects.Contains("if (overlord.IsHuman) continue;", StringComparison.Ordinal) &&
              !subjects.Contains("campaign.Player.Id == overlord.Id", StringComparison.Ordinal),
            "the computer does not annex the subjects of any person's country (campaign.Player differs between machines)");
        Check(GameDataLoaderTextHas("english", "chronicle.war_ends_soon") && GameDataLoaderTextHas("russian", "chronicle.war_ends_soon"),
            "the half-year warning before a war ends is written in English and Russian");
    }

    static bool GameDataLoaderTextHas(string language, string key) =>
        Directory.GetFiles(Path.Combine(Repo, "game", "localization", language), "*.json")
            .Any(file => File.ReadAllText(file).Contains("\"" + key + "\"", StringComparison.Ordinal));
}
