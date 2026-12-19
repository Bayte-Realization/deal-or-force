using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class ArmyHomecomingTests
{
    [TestSuite("--army-homecoming-only", Order = 4695, IncludeInDefaultRun = false,
        Description = "Homeland-preferring repatriation, peacetime enclave ReturnArmyHomeCommand, wartime pocket guard and AI homecoming")]
    public static void Run()
    {
        // Build a simple 5-province strip:
        //   1 (SAX mainland capital) -- 2 (SAX mainland coast) -- 3 (DNK neutral buffer) -- 4 (SAX isolated exclave / Funen) -- 5 (DNK neutral Zealand)
        static (Campaign c, Nation sax, Nation dnk) BuildStrip(bool atWar)
        {
            var c = new Campaign(2026) { ScenarioId = "homecoming_fixture", StepOpensNewDay = true };
            var sax = new Nation { Id = 0, Tag = "SAX", Name = "Saxony", MapIndex = 10, Population = 1_000_000, Gdp = 10f, Treasury = 1f, CapitalProvinceId = 1, CapitalStateMapIndex = 101 };
            var dnk = new Nation { Id = 1, Tag = "DNK", Name = "Denmark", MapIndex = 20, Population = 1_000_000, Gdp = 10f, Treasury = 1f, CapitalProvinceId = 5, CapitalStateMapIndex = 105 };
            c.AddNation(sax);
            c.AddNation(dnk);
            var states = new ushort[100 * 10];
            var owners = new ushort[100 * 10];
            for (var band = 0; band < 5; band++)
                c.States.Add(new ScenarioState { MapIndex = 101 + band, Id = "strip_" + band, NationMapIndex = band is 2 or 4 ? 20 : 10, Population = 100_000 });
            for (var y = 0; y < 10; y++)
            for (var x = 25; x < 75; x++)
            {
                var band = (x - 25) / 10; // 0..4 => provs 1..5 in center of globe (no 180-deg wrap)
                states[y * 100 + x] = (ushort)(101 + band);
                owners[y * 100 + x] = band is 2 or 4 ? (ushort)20 : (ushort)10;
            }
            c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, 100, 10, _ => false));
            if (atWar)
            {
                CampaignDiplomacy.Get(c, sax.Id, dnk.Id).Stance = DiplomaticStance.AtWar;
                c.Wars.Add(new StrategicWar { Id = 1, AttackerId = sax.Id, DefenderId = dnk.Id });
            }
            return (c, sax, dnk);
        }

        // 1. Repatriation off neutral ground (prov 5 Zealand) prefers capital-connected mainland (prov 2) over closer isolated exclave (prov 4 Funen).
        {
            var (c, sax, _) = BuildStrip(atWar: false);
            var army = new Army { Id = 1, NationId = sax.Id, Name = "1. SAX Division", ProvinceId = 5, StateMapIndex = 105, Personnel = 6000, Strength = 1f, Divisions = 1f };
            c.Armies.Add(army);
            MilitaryAccess.Tick(c);
            Require(army.ProvinceId == 2, $"Expected repatriation to mainland #2, got #{army.ProvinceId}");
            Console.WriteLine("PASS homecoming: neutral repatriation skips isolated exclave for capital mainland");
        }

        // 2. Peacetime division stranded on isolated enclave (prov 4 Funen) can return home via ReturnArmyHomeCommand; preview does not change fingerprint.
        {
            var (c, sax, _) = BuildStrip(atWar: false);
            var army = new Army { Id = 2, NationId = sax.Id, Name = "2. SAX Division", ProvinceId = 4, StateMapIndex = 104, Personnel = 6000, Strength = 1f, Divisions = 1f, CutOff = true, DaysCutOff = 9 };
            c.Armies.Add(army);
            var hashBefore = CampaignFingerprint.Of(c);
            var preview = ArmyHomecoming.AssessReturn(c, army);
            Require(CampaignFingerprint.Of(c) == hashBefore, "AssessReturn must not mutate campaign fingerprint");
            Require(preview.CanReturn && !preview.UsesLandMarch && preview.DestinationProvinceId == 2 && preview.RestDays >= 3,
                $"Expected stranded repatriation to #2, got {preview}");

            // Peacetime stranded division raises a clickable CampaignAlert pointing directly at the army.
            var alerts = CampaignAlerts.Read(c, sax);
            Require(alerts.Any(a => a.Id == "stranded_divisions" && a.TargetId == army.Id),
                "Expected stranded_divisions alert targeting the cut-off peacetime division");

            var cmd = new ReturnArmyHomeCommand { IssuerId = sax.Id, ArmyId = army.Id };
            cmd.Apply(c);
            Require(cmd.Outcome == ReturnHomeOutcome.Repatriated && army.ProvinceId == 2 && !army.CutOff && army.ReadyDay >= c.ElapsedDays + 3,
                $"Expected repatriated to #2, got {cmd.Outcome} prov=#{army.ProvinceId} cutOff={army.CutOff}");

            // Already home afterwards.
            var after = ArmyHomecoming.AssessReturn(c, army);
            Require(!after.CanReturn && after.Refusal == ArmyHomecoming.RefusalAlreadyHome, "Already home after return");
            Console.WriteLine("PASS homecoming: peacetime isolated enclave repatriates cleanly with regrouping rest");
        }

        // 3. Wartime encirclement guard: if Denmark is an active wartime enemy bordering Funen, ReturnArmyHomeCommand REFUSES!
        {
            var (c, sax, _) = BuildStrip(atWar: true);
            var army = new Army { Id = 3, NationId = sax.Id, Name = "3. SAX Division", ProvinceId = 4, StateMapIndex = 104, Personnel = 6000, Strength = 1f, Divisions = 1f, CutOff = true };
            c.Armies.Add(army);
            var preview = ArmyHomecoming.AssessReturn(c, army);
            Require(!preview.CanReturn && preview.Refusal == ArmyHomecoming.RefusalEncircled,
                $"Expected wartime encirclement refusal, got {preview}");
            var cmd = new ReturnArmyHomeCommand { IssuerId = sax.Id, ArmyId = army.Id };
            cmd.Apply(c);
            Require(cmd.Outcome == ReturnHomeOutcome.Rejected && army.ProvinceId == 4, "Must stay in pocket during war");
            Console.WriteLine("PASS homecoming: wartime pocket cannot escape via ReturnArmyHomeCommand");
        }

        // 4. When military access opens a legal land corridor, ReturnArmyHomeCommand uses a real land march (not repatriation).
        {
            var (c, sax, dnk) = BuildStrip(atWar: false);
            CampaignDiplomacy.Get(c, sax.Id, dnk.Id).MilitaryAccessByB = true;
            var army = new Army { Id = 4, NationId = sax.Id, Name = "4. SAX Division", ProvinceId = 4, StateMapIndex = 104, Personnel = 6000, Strength = 1f, Divisions = 1f };
            c.Armies.Add(army);
            var preview = ArmyHomecoming.AssessReturn(c, army);
            Require(preview.CanReturn && preview.UsesLandMarch && preview.DestinationProvinceId == 2,
                $"Expected land march via access, got {preview}");
            var cmd = new ReturnArmyHomeCommand { IssuerId = sax.Id, ArmyId = army.Id };
            cmd.Apply(c);
            Require(cmd.Outcome == ReturnHomeOutcome.MarchingHome && army.ProvinceId == 4 && army.Route.Count > 0,
                $"Expected real march order, got {cmd.Outcome} route={army.Route.Count}");
            Console.WriteLine("PASS homecoming: open land corridor issues ordinary march instead of repatriation");
        }

        // 5. At peace, ArmyHomecoming automatically brings stranded, starving AI/delegated enclave divisions home.
        {
            var (c, sax, _) = BuildStrip(atWar: false);
            var army = new Army { Id = 5, NationId = sax.Id, Name = "5. SAX Division", ProvinceId = 4, StateMapIndex = 104, Personnel = 6000, Strength = 1f, Divisions = 1f, CutOff = true, DaysCutOff = 12, SupplyLevel = 0.35f };
            c.Armies.Add(army);
            var free = new List<Army> { army };
            Require(ArmyHomecoming.NeedsReturns(c, sax, free), "NeedsReturns should detect starving cut-off enclave army");
            foreach (var _ in ArmyHomecoming.OrderReturnsStages(c, sax, free, 4)) { }
            Require(army.ProvinceId == 2 && !army.CutOff && free.Count == 0, $"Expected automatic homecoming to #2, got #{army.ProvinceId}");
            Console.WriteLine("PASS homecoming: automatic peacetime AI homecoming rescues stranded enclave divisions");
        }

        // 6. Immediate post-peace cleanup: signing peace immediately repatriates columns standing on former-enemy
        //    ground back to capital-connected mainland AND cancels stale manual DirectOrder marches into the former enemy.
        {
            var (c, sax, dnk) = BuildStrip(atWar: true);
            var war = c.Wars[0];
            var onEnemy = new Army { Id = 6, NationId = sax.Id, Name = "6. SAX Invader", ProvinceId = 5, StateMapIndex = 105, Personnel = 6000, Strength = 1f, Divisions = 1f };
            var marchingIn = new Army { Id = 7, NationId = sax.Id, Name = "7. SAX Manual", ProvinceId = 2, StateMapIndex = 102, Personnel = 6000, Strength = 1f, Divisions = 1f, DirectOrder = true, OrderProvinceId = 3, OrderStateMapIndex = 103 };
            marchingIn.Route.Add(3);
            c.Armies.Add(onEnemy);
            c.Armies.Add(marchingIn);
            // Also register a Stage-0 SeaLift targeting former-enemy province #5
            var liftArmy = new Army { Id = 8, NationId = sax.Id, Name = "8. SAX Marine", ProvinceId = 1, StateMapIndex = 101, Personnel = 6000, Strength = 1f, Divisions = 1f, DirectOrder = true, OrderProvinceId = 2 };
            liftArmy.Route.Add(2);
            c.Armies.Add(liftArmy);
            c.SeaLifts.Add(new SeaLiftOrder { Id = 1, NationId = sax.Id, FleetId = -1, PortProvinceId = 2, LandingProvinceId = 5, TargetProvinceId = 5, Stage = 0, ArmyIds = { 8 } });

            war.StartedDay = -200;
            PeaceNegotiation.Resolve(c, war, sax.Id, PeaceTerms.WhitePeace, requireAcceptance: false);
            Require(war.Ended, $"war ended ({war.LastNegotiation})");
            Require(onEnemy.ProvinceId == 2, $"Expected immediate post-peace repatriation to mainland #2, got #{onEnemy.ProvinceId}");
            Require(marchingIn.Route.Count == 0 && !marchingIn.DirectOrder && marchingIn.OrderProvinceId < 0,
                $"Expected stale manual march into former enemy to clear on peace (route={marchingIn.Route.Count}, direct={marchingIn.DirectOrder})");
            Require(c.SeaLifts.Count == 0 && liftArmy.Route.Count == 0,
                $"Expected Stage-0 SeaLift to former enemy to abort on peace (lifts={c.SeaLifts.Count}, route={liftArmy.Route.Count})");
            Console.WriteLine("PASS homecoming: peace immediately repatriates columns, drops stale manual attacks, and aborts obsolete sea lifts");
        }

        // 7. Revoking military access immediately repatriates the guest's columns off host territory and drops routes into it.
        {
            var (c, sax, dnk) = BuildStrip(atWar: false);
            var rel = CampaignDiplomacy.Get(c, sax.Id, dnk.Id);
            MilitaryAccess.Set(c, rel, dnk.Id, grant: true);
            var guest = new Army { Id = 9, NationId = sax.Id, Name = "9. SAX Guest", ProvinceId = 3, StateMapIndex = 103, Personnel = 6000, Strength = 1f, Divisions = 1f };
            var walker = new Army { Id = 10, NationId = sax.Id, Name = "10. SAX Walker", ProvinceId = 2, StateMapIndex = 102, Personnel = 6000, Strength = 1f, Divisions = 1f, DirectOrder = true, OrderProvinceId = 3 };
            walker.Route.Add(3);
            c.Armies.Add(guest);
            c.Armies.Add(walker);

            MilitaryAccess.Set(c, rel, dnk.Id, grant: false);
            Require(guest.ProvinceId == 2, $"Expected immediate repatriation on revoked access to #2, got #{guest.ProvinceId}");
            Require(walker.Route.Count == 0 && !walker.DirectOrder, "Expected route into revoking host to clear immediately");
            Console.WriteLine("PASS homecoming: revoking military access immediately repatriates guest armies and drops illegal routes");
        }

        // 8. Unresolved pending events survive save/load round-trip intact (with options & modifiers) and can be resolved after load.
        {
            var (c, sax, _) = BuildStrip(atWar: false);
            c.ConfigureSinglePlayer(sax.Id);
            c.PendingEvents.Add(new PendingCampaignEvent
            {
                Id = 42,
                NationId = sax.Id,
                Title = "Estates petition",
                Description = "The estates await an answer.",
                CreatedDay = c.ElapsedDays,
                ExpiresDay = c.ElapsedDays + 30,
                Options = new[]
                {
                    new CampaignEventOption
                    {
                        Title = "Grant petition",
                        Consequence = "Stability rises.",
                        Effect = ScriptedEffects.From(("stability", 0.05f)),
                        Modifiers = new[] { ("civic_reform", 180) }
                    },
                    new CampaignEventOption
                    {
                        Title = "Refuse",
                        Consequence = "Treasury preserved."
                    }
                }
            });
            var blob = SaveSystem.ExportNetworkSnapshot(c, "");
            var loaded = SaveSystem.ImportNetworkSnapshot(blob, "");
            Require(loaded.Success && loaded.Campaign is not null, "save/load round-trip succeeded: " + loaded.Warning);
            var restored = loaded.Campaign.PendingEvents.FirstOrDefault(e => e.Id == 42 && e.NationId == sax.Id);
            Require(restored is not null && restored.Title == "Estates petition" &&
                    restored.Options.Length == 2 && restored.Options[0].Title == "Grant petition" &&
                    restored.Options[0].Modifiers.Length == 1 && restored.Options[0].Modifiers[0].Id == "civic_reform",
                "unresolved pending event with options and modifiers survives save/load");
            var resolve = new ResolveCampaignEventCommand { IssuerId = sax.Id, EventId = 42, OptionIndex = 0 };
            resolve.Apply(loaded.Campaign);
            Require(loaded.Campaign.PendingEvents.Count == 0, "restored pending event resolves cleanly after loading save");
            Console.WriteLine("PASS events: unresolved pending event survives save/load and resolves cleanly");
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("ArmyHomecoming: " + detail);
    }
}
