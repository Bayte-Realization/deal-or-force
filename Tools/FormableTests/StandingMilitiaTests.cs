// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;
using DealOrForce.Simulation.Eras;

internal static class StandingMilitiaTests
{
    private const string Id = MilitiaCore.TemplateId;

    [TestSuite("--standing-militia-only", IncludeInDefaultRun = false,
        Description = "Paid militia orders, local alerts, quiet timer, unchanged old saves, service labels and 1619")]
    public static void Run()
    {
        using var catalogs = new ScenarioCatalogScope();
        string language = Loc.Language;
        try
        {
            EventCatalog.ResetCatalog();
            Check(Quiet(true) == Quiet(false), "same training, debit and surviving company for AI and player");
            Volunteers();
            Harvest(false);
            Harvest(true);
            Mod();
        }
        finally
        {
            Loc.Language = language;
            Availability.ResetCatalog();
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Standing militia: " + detail);
        Console.WriteLine("PASS standing militia " + detail);
    }

    private static Campaign World(bool human = true, bool early = false)
    {
        var c = ExclaveSupplyTests.Rack();
        c.Armies.Clear();
        c.ConfigureSinglePlayer(human ? 0 : 1);
        c.Nations[0].ManpowerReserve = 50_000;
        if (early)
        {
            c.Date = new GameDate(1619, 1, 1);
            c.InheritedIdentity = "1619";
            c.ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = LateModernEra.StageId(0) };
            c.ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces };
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(0, -1, 0, 0, 0), true);
        }
        return c;
    }

    private static void Advance(Campaign c, int days)
    {
        var date = c.Date;
        date.Advance(days * 24);
        c.Date = date;
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, c.ElapsedHours + days * 24L);
    }

    private static Campaign Reload(Campaign c)
    {
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var copy = SaveSystem.ReadBinary(buffer).Restore();
        copy.AttachProvinceTopology(c.ProvinceMap);
        return copy;
    }

    private static RaiseArmyCommand Order(Campaign c, int count = 1)
    {
        var command = new RaiseArmyCommand { IssuerId = 0, StateMapIndex = 1001, Divisions = count, TemplateId = Id };
        command.Apply(c);
        return command;
    }

    private static void Train(Campaign c)
    {
        int duration = c.Recruitment.Single().DurationDays;
        for (int i = 0; i < duration; i++)
        {
            Advance(c, 1);
            RecruitmentSystem.Tick(c);
        }
        Check(c.Recruitment.Count == 0, "paid batch completed");
    }

    private static (float, float, int) Quiet(bool human)
    {
        var c = World(human);
        var n = c.Nations[0];
        var quote = QuickAmountRules.EvaluateRecruitmentCap(c, n, c.States[0], Id);
        var cash = n.Treasury;
        var reserve = n.ManpowerReserve;
        int people = UnitTypeCatalog.Get(Id).RecruitmentPersonnel;
        Check(quote.MaxDivisions > 0 && quote.SingleCost > 0 && Order(c).FailureReason.Length == 0 &&
            c.Recruitment.Single().DurationDays == quote.Days && n.Treasury == cash - quote.SingleCost &&
            n.ManpowerReserve == reserve - people, $"quote, training time and paid order agree, human={human}");
        c = Reload(c); // An existing queue has reliable provenance even without a new field.
        n = c.Nations[0];
        Train(c);
        var paid = c.Armies.Single();
        Check(paid.RecruitedMilitia && paid.Personnel == people && paid.TemplateId == Id, "trained formation keeps its template");
        var fingerprint = CampaignFingerprint.Of(c);
        paid.RecruitedMilitia = false;
        Check(CampaignFingerprint.Of(c) != fingerprint, "service type participates in the fingerprint");
        paid.RecruitedMilitia = true;
        Check(MilitiaCore.Found(c, n, c.States[0]), "district answers its own alert");
        var temporary = c.Armies.Last();
        temporary.Name = paid.Name;
        temporary.Equipment = paid.Equipment;
        MilitiaCore.Tick(c);
        int start = c.ElapsedDays;
        Check(!temporary.RecruitedMilitia && n.MilitiaQuietSince[temporary.Id] == start &&
            !n.MilitiaQuietSince.ContainsKey(paid.Id), "identical names cannot confer standing service");
        Advance(c, MilitiaCore.Weights.StandDownDays - 1);
        c = Reload(c);
        n = c.Nations[0];
        MilitiaCore.Tick(c);
        Check(c.Armies.Count == 2 && c.Armies.Single(a => a.Id == paid.Id).RecruitedMilitia,
            "both companies still present just before local stand-down after a save");
        Advance(c, 1);
        MilitiaCore.Tick(c);
        var survivor = c.Armies.Single();
        Check(survivor.Id == paid.Id && survivor.RecruitedMilitia && survivor.Personnel == people &&
            n.Treasury == cash - quote.SingleCost && n.ManpowerReserve == reserve - people,
            "only the alert stands down, no second bill or reserve credit");
        var result = (n.Treasury, n.ManpowerReserve, survivor.Personnel);
        var dismiss = new DisbandArmiesCommand { IssuerId = n.Id, ArmyIds = new[] { survivor.Id } };
        float after = n.ManpowerReserve + people * c.Defines.ArmyStandDownReturn;
        dismiss.Apply(c);
        dismiss.Apply(c);
        Check(c.Armies.Count == 0 && n.ManpowerReserve == after, "explicit discharge returns the normal share once");
        return result;
    }

    private static void Volunteers()
    {
        var c = World();
        c.Wars.Add(new StrategicWar { Id = 17, AttackerId = 1, DefenderId = 0 });
        Order(c, 2);
        Train(c);
        var a = c.Armies[0];
        var b = c.Armies[1];
        MilitiaCore.Found(c, c.Nations[0], c.States[0]);
        var local = c.Armies.Last();
        foreach (var army in c.Armies)
        {
            army.Personnel = 3000;
            army.Strength = 3000f / army.MaxPersonnel;
        }
        MilitiaCore.Tick(c);
        Check(a.Personnel == 3000 && b.Personnel == 3000 && local.Personnel > 3000, "only alerts receive local volunteers");
        var mixed = new ConsolidateArmiesCommand { IssuerId = 0, ArmyIds = new[] { a.Id, local.Id } };
        mixed.Apply(c);
        Check(mixed.Merged == 0 && mixed.Refusal == Loc.Get("militia.mixed") && c.Armies.Count == 3,
            "consolidation cannot convert a temporary formation");
        var fold = new ConsolidateArmiesCommand { IssuerId = 0, ArmyIds = new[] { a.Id, b.Id } };
        fold.Apply(c);
        Check(fold.Merged == 1 && c.Armies.Single(x => x.RecruitedMilitia).Personnel == 6000 &&
            !local.RecruitedMilitia, "commissioned formations can consolidate normally");
    }

    private static void Harvest(bool localFirst)
    {
        var c = World(early: true);
        var n = c.Nations[0];
        if (localFirst) MilitiaCore.Found(c, n, c.States[0]);
        Order(c, 2);
        Train(c);
        if (!localFirst) MilitiaCore.Found(c, n, c.States[0]);
        EventChains.RaiseDue(c);
        var p = c.PendingEvents.Single();
        Check(p.Muster != null && p.Muster.ArmyId == c.Armies[0].Id &&
            c.Armies.Count(a => a.Sowing != null) == 1 && c.Armies.Count(a => a.RecruitedMilitia) == 2,
            $"first eligible company owns the single petition, local first={localFirst}");
        float paid = n.Treasury - IncomePenalties.WeeklyBase(c, n) * 52f * .003f;
        var answer = new ResolveCampaignEventCommand { IssuerId = 0, EventId = p.Id, OptionIndex = 1 };
        answer.Apply(c);
        answer.Apply(c);
        MilitiaCore.Found(c, n, c.States[1]);
        EventChains.RaiseDue(c);
        Check(c.PendingEvents.Count == 0 && c.ScheduledEvents.Single().Muster.Choice == 1 && n.Treasury == paid,
            "a second muster cannot hire or charge the same hands again");
    }

    private static void Mod()
    {
        var c = World();
        var n = c.Nations[0];
        using var disable = JsonDocument.Parse("""{"units":{"militia":{"enabled":false}}}""");
        using var enable = JsonDocument.Parse("""{"units":{"militia":{"enabled":true}}}""");
        Availability.Merge(disable.RootElement);
        var cash = n.Treasury;
        Check(!RecruitmentSystem.IsTemplateAvailable(c, n, Id) && Order(c).FailureReason.Length > 0 &&
            n.Treasury == cash && c.Recruitment.Count == 0 && MilitiaCore.Found(c, n, c.States[0]),
            "a mod can forbid new orders without suppressing local alerts");
        Availability.Merge(enable.RootElement);
        var original = UnitTypeCatalog.Get(Id);
        var quiet = MilitiaCore.Weights.StandDownDays;
        try
        {
            using var rule = JsonDocument.Parse("""{"name":"Harbour watch","training_days":9,"recruitment_personnel":8200}""");
            Check(UnitTypeCatalog.Override(Id, rule.RootElement) && Order(c).FailureReason.Length == 0,
                "template and orders can be restored by a mod");
            MilitiaCore.Weights.StandDownDays = 17;
            var model = UnitTypeCatalog.Get(Id);
            foreach (string language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                var keys = Loc.Keys(language);
                Check(new[] { "militia.local", "militia.standing", "militia.local_terms", "militia.standing_terms", "militia.mixed" }.All(keys.Contains) &&
                    MilitiaCore.ServiceName(model, true).Contains("Harbour watch") &&
                    MilitiaCore.ServiceName(model, false) != MilitiaCore.ServiceName(model, true) &&
                    MilitiaCore.ServiceTerms(false).Contains("17") && !MilitiaCore.ServiceTerms(true).Contains("17"),
                    language + " order name and quiet timer use live data");
            }
            Train(c);
            Check(c.Armies.Single(a => a.RecruitedMilitia).Personnel == 8200, "paid strength comes from the modded order");
        }
        finally
        {
            MilitiaCore.Weights.StandDownDays = quiet;
            UnitTypeCatalog.Override(Id, JsonSerializer.SerializeToElement(new
            {
                name = original.Name, training_days = original.TrainingDays, recruitment_personnel = original.RecruitmentPersonnel
            }));
        }
    }
}
