// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class MainlandPressureTests
{
    private const string Shock = "mainland_regime_shock";

    // Recorded Tactical daily control, not a balance golden. Sign is gained/lost.
    private static readonly (int Day, int Province)[] First =
    {
        (77,18348), (95,13613), (113,14066), (131,13992), (149,13393), (166,-13992),
        (186,18332), (204,13020), (240,18327), (243,-13020), (258,13150), (276,12909),
        (298,-12909), (312,18325), (313,-14066), (313,-18327), (328,-13150),
        (328,-13393), (328,-13613), (328,-18325), (328,-18332), (328,-18348)
    };

    private static readonly (int Day, int Province)[] Second =
    {
        (77,18348), (95,13613), (113,14066), (131,13992), (148,-13992), (167,13393),
        (178,-14066), (186,18332), (203,13258), (231,-13258), (257,13258), (281,-13258),
        (287,-18332), (293,13992), (314,-13992), (329,13546), (339,-13393), (339,-13546),
        (339,-13613), (339,-18348)
    };

    [TestSuite("--mainland-pressure-only", IncludeInDefaultRun = false,
        Description = "Regional mainland occupation, shock duration, counter-landings and saved pressure")]
    public static void Run()
    {
        string previous = MapCatalog.ActiveMapId;
        try
        {
            Require(MapCatalog.SetActiveMap(MapCatalog.TacticalId), "Tactical available");
            ProvinceOwnership.ResetCatalog();
            ModifierCatalog.ResetCatalog();
            var c = Campaign.CreateBootstrap(42);
            c.MapId = MapCatalog.TacticalId;
            Require(ScenarioWorldCheck.AttachMap(c, out var error), "Tactical map " + error);
            Require(c.ProvinceMap.ProvinceCount == 18493, "recorded Tactical geometry");
            Replay(c, First, counterLanding: true);
            var second = Campaign.CreateBootstrap(518876273);
            second.MapId = MapCatalog.TacticalId;
            // Attaching the first campaign already split regions for its opening factions.
            // The second campaign needs the authored raster, without those dynamic IDs.
            Require(ScenarioWorldCheck.AttachMap(second, out error), "second Tactical map " + error);
            Replay(second, Second, counterLanding: false);
            PressureClock(second);
            SavedLoss(second);
        }
        finally
        {
            MapCatalog.SetActiveMap(previous);
            ProvinceOwnership.ResetCatalog();
            MapRasterCatalog.ResetCatalog();
            MainlandReclamation.Tally.Clear();
        }
        Console.WriteLine("PASS mainland-pressure: two Tactical curves, both directions, save and recovery");
    }

    private static void Replay(Campaign c, (int Day, int Province)[] changes, bool counterLanding)
    {
        var holder = c.NationByTag("TWN");
        var rival = c.NationByTag("CHN");
        c.IsPaused = false;
        Day(c, 69);
        var war = counterLanding
            ? CampaignDiplomacy.DeclareWar(c, rival.Id, holder.Id, holder.CapitalStateMapIndex, "reunification")
            : CampaignDiplomacy.DeclareWar(c, holder.Id, rival.Id, 1023, "reconquest");
        Require(war != null && MainlandReclamation.IsMainlandLiberator(c, war, holder, rival), "both war directions");
        var inland = c.StatesOf(rival).First(s => s.MapIndex != 1023);
        var initial = inland.Radicalism;
        var held = new HashSet<int>();
        int oldExpiry = 0;
        for (int day = 77; day < changes[^1].Day; day++)
        {
            Day(c, day);
            foreach (var move in changes)
                if (move.Day == day) Apply(c, held, move.Province);
            if (day == 77 || (day % 30 == 15 && held.Count >= 3)) oldExpiry = day + 180;
            if (day == 78) ModifierSystem.Tick(c);
            MainlandReclamation.Tick(c);
            if (day == 77) Require(inland.Radicalism == initial, "a beachhead has no immediate inland surge");
            Require(ModifierSystem.Has(rival, Shock) == (day == 77), "no prolonged minor shock day " + day);
        }
        Require(oldExpiry == 495, "former count-based expiry");
        Require(held.Count > 0, "last pre-peace footprint");
        foreach (var p in held) c.ProvinceController[p] = (ushort)rival.MapIndex;
        Require(!rival.DecisionAvailableDay.Keys.Any(k => k.StartsWith(MainlandPressure.Prefix, StringComparison.Ordinal)),
            "no exposure debt for the recorded footprints");
    }

    private static void Apply(Campaign c, HashSet<int> held, int delta)
    {
        int p = Math.Abs(delta);
        var owner = c.NationByTag("CHN");
        Require(c.ProvinceMap.ProvinceToNation[p] == owner.MapIndex, "recorded owner " + p);
        Require(delta > 0 ? held.Add(p) : held.Remove(p), "transition " + delta);
        c.ProvinceController[p] = (ushort)(delta > 0 ? c.NationByTag("TWN").MapIndex : owner.MapIndex);
    }

    private static void PressureClock(Campaign c)
    {
        Require(MainlandPressure.Exposure(50, 100) == 0, "requires a majority");
        Require(MainlandPressure.Exposure(75, 100) == .5, "partial regional loss");
        Require(MainlandPressure.Units(.025) == 5 && MainlandPressure.Units(.05) == 10, "population dose");
        var holder = c.NationByTag("TWN");
        var rival = new Nation();
        var effect = new MainlandPressure(c, holder, rival);
        var human = new Nation { IsHuman = true };
        var humanEffect = new MainlandPressure(c, holder, human);
        effect.Bridgehead();
        humanEffect.Bridgehead();
        Require(human.Modifiers.Single(m => m.Id == Shock).ExpiresDay ==
            rival.Modifiers.Single(m => m.Id == Shock).ExpiresDay, "equal initial duration");
        for (int day = 400; day <= 413; day++)
        {
            Day(c, day);
            Require(effect.Earn(801, 5) == (day == 413), "half dose takes fourteen days");
            Require(humanEffect.Earn(801, 5) == (day == 413), "identical accumulation for a human");
            Require(!effect.Earn(801, 10), "a second review cannot double credit");
        }
        for (int day = 420; day < 470; day += 2)
        {
            Day(c, day);
            Require(!effect.Earn(802, 10), "flipping one province cannot build pressure");
        }
        Require(ModifierSystem.Grant(c, rival, Shock, 180), "legacy grant");
        effect.Bridgehead();
        Require(rival.Modifiers.Single(m => m.Id == Shock).ExpiresDay == c.ElapsedDays + 180, "preserve legacy duration");
    }

    private static void SavedLoss(Campaign c)
    {
        var holder = c.NationByTag("TWN");
        var rival = c.NationByTag("CHN");
        var effect = new MainlandPressure(c, holder, rival);
        var occupied = new Dictionary<int, int>();
        foreach (var region in c.StatesOf(rival).OrderByDescending(r => r.Population))
        {
            foreach (var p in c.ProvinceMap.ProvincesOfState(region.MapIndex))
                c.ProvinceController[p] = (ushort)holder.MapIndex;
            occupied[region.MapIndex] = 1;
            if (effect.DailyUnits(occupied) == 10) break;
        }
        Require(effect.DailyUnits(occupied) == 10, "major loss registers");
        for (int day = 500; day <= 505; day++)
        {
            Day(c, day);
            effect.Review(803, occupied);
        }
        Require(!ModifierSystem.Has(rival, Shock), "six days do not pay a week");
        var fp = CampaignFingerprint.Of(c);
        var key = rival.DecisionAvailableDay.Keys.Single(k =>
            k.StartsWith(MainlandPressure.Prefix, StringComparison.Ordinal) && k.EndsWith("/held", StringComparison.Ordinal));
        rival.DecisionAvailableDay[key]--;
        Require(CampaignFingerprint.Of(c) != fp, "the accumulated balance participates in the fingerprint");
        rival.DecisionAvailableDay[key]++;
        var bytes = SaveSystem.ExportNetworkSnapshot(c, "pressure");
        var result = SaveSystem.ImportNetworkSnapshot(bytes, "pressure");
        Require(result.Success, "restore " + result.Warning);
        var loaded = result.Campaign;
        loaded.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        Require(CampaignFingerprint.Of(loaded) == fp, "saved pressure fingerprint");
        var next = new MainlandPressure(loaded, loaded.NationById(holder.Id), loaded.NationById(rival.Id));
        next.Review(803, occupied);
        Require(CampaignFingerprint.Of(loaded) == fp, "no duplicate after reload");
        Day(loaded, 506);
        next.Review(803, occupied);
        var active = loaded.NationById(rival.Id).Modifiers.Single(m => m.Id == Shock);
        Require(active.ExpiresDay == 514, "seven subsequent daily passes");
        Day(loaded, 514);
        ModifierSystem.Tick(loaded);
        Require(!ModifierSystem.Has(loaded.NationById(rival.Id), Shock), "a lost position does not renew itself");
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, (long)day * 24);
    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("mainland-pressure: " + detail);
    }
}
