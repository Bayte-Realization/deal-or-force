using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class DispatchPrintTests
{
    [TestSuite("--dispatch-print-only", IncludeInDefaultRun = false,
        Description = "Original dispatch period, live player setting, printable palettes, template and simulation neutrality.")]
    public static void Run()
    {
        var world = ExclaveSupplyTests.Rack();
        var binding = SettingsCatalog.CurrentCampaign;
        var previous = SettingsCatalog.Chosen(DispatchPrintStyle.Setting);
        try
        {
            SettingsCatalog.CurrentCampaign = () => world;
            var option = SettingsCatalog.Of(DispatchPrintStyle.Setting);
            Check(option is { Kind: SettingKind.Choice, Campaign: false, NeedsRestart: false, DefaultValue: "period" } &&
                  option.Labels.Count == option.Values.Count && option.Values.Count == 5,
                "a live interface option belonging to the reader");
            foreach (var language in new[] { "english", "russian" })
                Check(option.Labels.Append(option.Name).Append(option.Description).All(k =>
                      !string.IsNullOrEmpty(Loc.TextIn(language, k))), language + " selector and explanation");

            world.Date = new GameDate(1619, 1, 1);
            Check(DispatchPrintStyle.OriginalEra(world, 0) == "" &&
                  !Period("").Styled && !Period("unknown_addon").Styled,
                "no assumed era from a date, an unknown set or a neutral campaign");
            Check(Period("confessional").Id == "folio" && Period("revolutions").Id == "folio" &&
                  Period("industrial").Id == "press" && Period("imperialism").Id == "press" &&
                  Period("late_cold_war").Id == "cable" && Period("multipolar").Id == "cable",
                "the 1619, 1854 and 1986 eras and later stages use the declared tokens");
            Check(!DispatchPrintStyle.Resolve("industrial", "period", "none").Styled &&
                  !DispatchPrintStyle.Resolve("industrial", "neutral", "scenario").Styled &&
                  !DispatchPrintStyle.Resolve("industrial", "gone", "scenario").Styled,
                "base-only, neutral and missing choices keep the original interface");
            var folio = Period("confessional");
            var press = Period("industrial");
            var cable = Period("late_cold_war");
            Check(folio.Paper != cable.Paper && folio.Frame != cable.Frame &&
                  folio.HeadingFace != cable.HeadingFace && folio.Capitals != cable.Capitals,
                "paper, typography, heading treatment and frame are distinct");
            Check(press.Frame == 4 && press.Paper != folio.Paper && press.Paper != cable.Paper &&
                  press.HeadingFace == folio.HeadingFace && press.BodyFace == cable.BodyFace &&
                  press.Legible(press.Rule) && press.Legible(press.Accent) &&
                  Loc.TextIn("english", "dispatch.press.masthead") == "The Chronicle" &&
                  Loc.TextIn("russian", "dispatch.press.masthead") == "Хроника",
                "the broadsheet has its own legible rules, masthead and mixed typography");
            Check(DispatchPrintStyle.MastheadToken(new() { Era = "industrial", ChronicleKind = "era_choice" }) == "masthead" &&
                  DispatchPrintStyle.MastheadToken(new() { Era = "imperialism" }) == "review" &&
                  Loc.TextIn("english", "dispatch.press.review") == "The Review" &&
                  Loc.TextIn("russian", "dispatch.press.review") == "Обозрение",
                "the ordinary review and recorded chronicle have distinct titles");
            Check(DispatchPrintStyle.MastheadToken(null) is null && DispatchPrintStyle.MastheadToken(new()) is null &&
                  DispatchPrintStyle.MastheadToken(new() { Era = "industrial", ChronicleKind = "diplomacy" }) is null &&
                  DispatchPrintStyle.MastheadToken(new() { Era = "industrial", ChronicleKind = "era_choice", Record = false }) is null,
                "service requests, diplomatic offers and unrecorded events are not newspaper articles");
            Check(InterfaceSkin.Tokens.Count(t => t.Token.StartsWith("dispatch.", StringComparison.Ordinal)) == 12 &&
                  !InterfaceSkin.Overridden.Any(k => k.StartsWith("dispatch.", StringComparison.Ordinal)),
                "all twelve shipped dispatch colours match the compiled palette");

            world.ScenarioMeta = new ScenarioMetadata { EraSet = LateModernEra.SetId, Era = "late_cold_war" };
            LateModernEra.Start(world);
            world.Date = new GameDate(2005, 1, 1);
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(world, 7L * 24);
            LateModernEra.Tick(world);
            Check(world.HistoricalEra?.Id == "globalisation" && DispatchPrintStyle.OriginalEra(world, 7) == "globalisation" &&
                  DispatchPrintStyle.OriginalEra(world, 6) == "late_cold_war" &&
                  DispatchPrintStyle.OriginalEra(world, 6, "industrial") == "industrial",
                "a prior clipping keeps its recorded period and authored stories retain their own origin");
            world.HistoricalEra = LateModernEra.Restore(world, world.HistoricalEra.Clock);
            Check(DispatchPrintStyle.OriginalEra(world, 6) == "" && DispatchPrintStyle.OriginalEra(world, 10) == "",
                "a missing historical crossing or a future date stays unknown");

            var stamp = CampaignFingerprint.Of(world);
            var errors = new List<string>();
            var sample = Path.GetFullPath(Path.Combine(GameDataLoader.DataFolder("interface"), "..", "..",
                "mods", "_templates", "dispatch_print"));
            SettingsCatalog.Merge(File.ReadAllText(Path.Combine(sample, "common", "settings", "99_dispatch_print.json")), errors);
            InterfaceSkin.LoadDirectory(Path.Combine(sample, "interface"), errors);
            foreach (var language in new[] { "english", "russian" })
                Loc.Merge(language, File.ReadAllText(Path.Combine(sample, "localization", language + ".json")), errors);
            Check(errors.Count == 0 && option.Values.Last() == "gazette" &&
                  Loc.TextIn("russian", option.Labels.Last()) == "Портовая газета",
                "the template adds a translated selectable style " + string.Join(" / ", errors));
            Check(Period("industrial") is { Id: "gazette", Frame: 3 } && Period("confessional") == folio &&
                  Period("imperialism") == press && Period("late_cold_war") == cable, "the template overrides the industrial period alone");
            foreach (var id in new[] { "folio", "press", "cable", "gazette", "neutral" })
            {
                SettingsCatalog.Store(DispatchPrintStyle.Setting, id);
                var actual = DispatchPrintStyle.Current("industrial");
                Check((id == "neutral" ? !actual.Styled : actual.Id == id) &&
                      !world.Settings.ContainsKey(DispatchPrintStyle.Setting) && CampaignFingerprint.Of(world) == stamp,
                    id + " changes neither campaign settings nor fingerprint");
            }
            InterfaceSkin.Merge("""{"metrics":{"dispatch.gazette.frame":4}}""", "test", errors);
            Check(Period("industrial") is { Id: "gazette", Frame: 4 } && Period("imperialism") == press,
                "a mod can select newspaper rules independently of its palette");
            InterfaceSkin.Merge("""{"colors":{"dispatch.gazette.ink":"#392336"}}""", "test", errors);
            Check(!DispatchPrintStyle.Resolve("industrial", "gazette", "scenario").Styled &&
                  Period("industrial") == press, "unreadable mod paper falls back to the broadsheet");
            var choices = option.Values.ToArray();
            var labels = option.Labels.ToArray();
            var position = option.Values.IndexOf("press");
            option.Values.RemoveAt(position);
            option.Labels.RemoveAt(position);
            Check(Period("industrial") == folio && Period("imperialism") == folio,
                "old mods replacing the list without press preserve the old folio");
            option.Values.Insert(position, choices[position]);
            option.Labels.Insert(position, labels[position]);
            InterfaceSkin.Merge("""{"metrics":{"dispatch.press.frame":99}}""", "test", errors);
            Check(Period("industrial") == folio && Period("imperialism") == folio,
                "a missing or invalid broadsheet retains the old folio");
            InterfaceSkin.Merge("""{"metrics":{"dispatch.folio.frame":99}}""", "test", errors);
            Check(!Period("industrial").Styled && Period("multipolar") == cable,
                "an invalid frame does not damage the other periods");
        }
        finally
        {
            SettingsCatalog.CurrentCampaign = binding;
            SettingsCatalog.Store(DispatchPrintStyle.Setting, previous);
            Loc.ResetCatalog();
            SettingsCatalog.ResetCatalog();
            InterfaceSkin.ResetCatalog();
        }
    }

    private static DispatchPrintStyle Period(string era) => DispatchPrintStyle.Resolve(era, "period", "scenario");

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Dispatch print " + label);
        Console.WriteLine("PASS dispatch print " + label);
    }
}
