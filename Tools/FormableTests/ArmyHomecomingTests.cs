using System;
using System.Collections.Generic;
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
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("ArmyHomecoming: " + detail);
    }
}
