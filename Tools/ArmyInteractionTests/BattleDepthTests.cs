using System;
using System.Linq;
using DealOrForce.Simulation;

// S22. A plains border with a one-province retreat for each side. Both sides
// have identical infantry unless an input changes. The seed supplies each
// country's own commanders, government and fighting spirit in the main matrix.
static partial class BattleDepthTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("FAIL battle depth: " + message);
    }

    static Campaign Fixture(int seed, int attackers, int defenders, float supply = 1f,
        float entrenchment = 0f, bool mirror = false, float planning = 0f, bool equalStaff = false)
    {
        const int width = 128, height = 32;
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        var rgb = new byte[states.Length * 3];
        int attacker = mirror ? 1 : 0, defender = 1 - attacker;
        for (var i = 0; i < states.Length; i++)
        {
            var p = i % width / 32 + 1;
            states[i] = (ushort)(3000 + p);
            owners[i] = (ushort)(500 + (p < 3 ? attacker : defender));
            rgb[i * 3 + 2] = (byte)p;
        }
        var topology = ProvinceTopology.FromColorRaster(states, owners, width, height,
            new RgbDataMap(width, height, rgb), Enumerable.Range(1, 4).ToDictionary(p => p, p => p));
        var c = new Campaign(seed) { ScenarioId = "battle_depth_fixture" };
        c.Defines.HoursPerTick = 24;
        c.Defines.FrontStaffCallsUpIdle = false;
        if (equalStaff)
            c.Defines.WarSpiritSpread = c.Defines.WarSpiritCollapseSwing = c.Defines.WarSpiritSurpriseSwing = 0;
        for (var i = 0; i < 2; i++)
            c.Nations.Add(new Nation { Id = i, MapIndex = 500 + i, Tag = "BD" + i,
                Name = "Country " + i, Population = 10_000_000, Gdp = 100, Treasury = 20,
                ArmyExperience = 100, PoliticalPoints = 100,
                HeadOfStateTrait = equalStaff ? Rulers.AllTraits.First().Id : "",
                NationalCourseActive = !equalStaff });
        for (var p = 1; p <= 4; p++)
        {
            var nation = p < 3 ? attacker : defender;
            c.States.Add(new ScenarioState { Id = "depth_" + p, Name = "Region " + p,
                MapIndex = 3000 + p, NationMapIndex = 500 + nation,
                NationId = "BD" + nation, Population = 1_000_000 });
        }
        c.AttachProvinceTopology(topology);
        c.Armies.Clear();
        if (equalStaff)
        {
            c.ArmyGroups.Clear();
            for (int i = 0; i < 2; i++)
                c.ArmyGroups.Add(new ArmyGroup { Id = 40 + i, NationId = i, StaffSkill = .5f,
                    Commander = "Equal staff", CommanderTrait = "steady" });
        }
        var war = new StrategicWar { Id = 883, AttackerId = attacker, DefenderId = defender,
            LastFrontDay = c.ElapsedDays, FrontDirty = false };
        c.Wars.Add(war);
        var battle = new LandBattle { Id = 884, WarId = war.Id, ProvinceId = 3,
            AttackerId = attacker, DefenderId = defender };
        c.Battles.Add(battle);
        for (var i = 0; i < attackers + defenders; i++)
        {
            bool attack = i < attackers;
            int province = attack ? 2 : 3;
            var army = new Army
            {
                Id = i, NationId = attack ? attacker : defender, BattleId = battle.Id,
                ProvinceId = province, StateMapIndex = topology.ProvinceToState[province],
                OrderKind = attack ? ArmyOrder.AdvanceFront : ArmyOrder.DefendFront,
                OrderProvinceId = attack ? 3 : -1, AssignedWarId = war.Id, PlanActive = true,
                Divisions = 1, Personnel = 15_000, MaxPersonnel = 15_000, TemplateId = "line_infantry",
                Organisation = 1, Strength = 1, Equipment = 1, Cohesion = 1, Experience = .5f,
                SupplyLevel = attack ? supply : 1f, Entrenchment = attack ? 0f : entrenchment,
                Planning = attack ? planning : 0f
            };
            c.Armies.Add(army);
            if (equalStaff) army.ArmyGroupId = 40 + army.NationId;
            (attack ? battle.Attackers : battle.Defenders).Add(army.Id);
        }
        return c;
    }

    // Keep the economic and staff conditions fixed. Advance the battle's real
    // clock for fortune, tactics and the deterministic reinforcement roll.
    static void Day(Campaign c)
    {
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, c.ElapsedHours + 24);
        Warfare.Tick(c);
    }

    static void FixedDamage(Campaign c, float loss)
    {
        var d = c.Defines;
        d.MinOrganisationDamage = d.MaxOrganisationDamage = d.BaseOrganisationDamage = loss;
        d.CounterattackOrganisationBonus = d.CounterattackDefenderRelief = 0;
        d.BreakthroughOrganisationBonus = d.BreakthroughAttackerRelief = 0;
    }

    static void LastFormation()
    {
        foreach (var attacker in new[] { true, false })
        {
            var c = Fixture(555, 2, 2);
            FixedDamage(c, .04f);
            var b = c.Battles.Single();
            var pair = attacker ? b.Attackers : b.Defenders;
            c.Armies[pair[0]].Organisation = .12f;
            c.Armies[pair[1]].Organisation = .06f;
            Day(c);
            var last = b.Rounds[^1];
            var average = attacker ? last.AttackerOrganisation : last.DefenderOrganisation;
            Check(average < c.Defines.BattleBreakOrganisation &&
                c.Armies[pair[0]].Organisation > c.Defines.BattleBreakOrganisation && !b.Ended,
                "one ready formation can hold despite the broken neighbour");
            Day(c);
            Check(b.Ended && b.WinnerId == (attacker ? b.DefenderId : b.AttackerId),
                "side withdraws when the final formation breaks");
        }
        Console.WriteLine("PASS both sides hold until the last ready formation breaks");
    }

    static void Rotation()
    {
        var c = Fixture(730, 7, 5);
        foreach (var unit in c.Armies) unit.DirectOrder = true;
        FixedDamage(c, .09f);
        var b = c.Battles.Single();
        bool attackRelieved = false, defenceRelieved = false;
        for (var i = 0; i < 12; i++)
        {
            var before = c.Armies.Select(a => a.Organisation).ToArray();
            Day(c);
            attackRelieved |= b.AttackerChange == BattleReadout.LineChange.DifferentUnits;
            defenceRelieved |= b.DefenderChange == BattleReadout.LineChange.DifferentUnits;
            Check(!b.Ended && c.Armies.All(a => a.Organisation <= before[a.Id]),
                "rotation does not heal a single unit");
            var estimate = BattleReadout.Assess(b, c.Defines.BattleBreakOrganisation);
            Check(estimate.Known && estimate.AttackerDays > 0 && estimate.DefenderDays > 0,
                "ready reserves sustain both sides even as the first lines break");
        }
        Check(b.Rounds[^1].DefenderOrganisation > b.Rounds[^2].DefenderOrganisation + .4f &&
            defenceRelieved && attackRelieved,
            "both rising averages are identified as changes of line");
        var snapshot = BattleTelemetry.Build(c, b);
        var line = BattleReadout.Deployed(snapshot.Defender, c.Defines.BattleBreakOrganisation);
        Check(snapshot.Defender.InLineCount == 1 && snapshot.Defender.ReserveCount == 4 &&
            line.ReadyReserves == 0 && line.ReadyPersonnel == 0 && line.LinePersonnel > 0,
            "spent reserves are not counted as relief");
        Console.WriteLine("PASS relief raises the line average without healing individual units");
    }

    static void ReserveExposureOverride()
    {
        var c = Fixture(555, 70, 7, .60f);
        c.Defines.ReserveExposure = 0f;
        Day(c);
        var b = c.Battles.Single();
        Check(c.Armies.All(unit => b.LastAttackerLine.Contains(unit.Id) || b.LastDefenderLine.Contains(unit.Id) ||
            (unit.Organisation == 1f && unit.Personnel == 15_000)),
            "a mod disabling reserve exposure keeps waiting formations untouched");
        var before = c.Armies.Select(a => a.Organisation).ToArray();
        MilitaryOperations.Tick(c);
        Check(c.Armies.All(army => army.Organisation == before[army.Id]),
            "the daily recovery pass does not restore troops in battle");
        Console.WriteLine("PASS reserve exposure override and active battle recovery guard");
    }

    static void Mobilisation()
    {
        foreach (bool pool in new[] { false, true })
        foreach (bool attacker in new[] { true, false })
        {
            var c = Fixture(730, 6, 6);
            c.Defines.ServicePoolEnabled = pool;
            var b = c.Battles.Single();
            var roster = attacker ? b.Attackers : b.Defenders;
            var nation = c.NationById(attacker ? b.AttackerId : b.DefenderId);
            var side = roster.Select(id => c.Armies[id]).ToArray();
            foreach (var army in side) army.Organisation = .2f;
            side[1].CutOff = true;
            side[2].SupplyLevel = .1f;
            side[3].EmbarkedFleetId = 1;
            side[4].ContractUntilDay = 30;
            side[5].LentById = 5;
            var decision = new TakeDecisionCommand { IssuerId = nation.Id, DecisionId = "emergency_mobilisation" };
            decision.Apply(c);
            decision.Apply(c);
            Check(nation.DecisionAvailableDay.ContainsKey(decision.DecisionId) && Math.Abs(side[0].Organisation - .42f) < .001f,
                "eligible units still receive a paid readiness benefit once");
            Check(side.Skip(1).All(a => a.Organisation == .2f), "the decision cannot restore unreachable combatants");
        }

        var world = Fixture(555, 2, 2);
        var battle = world.Battles.Single();
        FixedDamage(world, .04f);
        foreach (var unit in world.Armies) unit.Organisation = .5f;
        Day(world);
        new TakeDecisionCommand { IssuerId = battle.DefenderId, DecisionId = "emergency_mobilisation" }.Apply(world);
        Day(world);
        Check(battle.DefenderChange == BattleReadout.LineChange.SameUnits &&
            battle.AttackerChange == BattleReadout.LineChange.None,
            "real recovery by the same units is distinguished from rotation");
        Console.WriteLine("PASS paid recovery, eligibility, cooldown and visible organisation change");
    }

    static void SameRound(Campaign left, LandBattle a, Campaign right, LandBattle b)
    {
        var first = a.Rounds[^1];
        var second = b.Rounds[^1];
        Check(first.AttackerPower == second.AttackerPower && first.DefenderPower == second.DefenderPower &&
            first.AttackerOrganisation == second.AttackerOrganisation && first.DefenderOrganisation == second.DefenderOrganisation &&
            first.AttackerLosses == second.AttackerLosses && first.DefenderLosses == second.DefenderLosses &&
            a.LastAttackerLine.SequenceEqual(b.LastAttackerLine) && a.LastDefenderLine.SequenceEqual(b.LastDefenderLine) &&
            a.AttackerTactic == b.AttackerTactic && a.DefenderTactic == b.DefenderTactic &&
            a.Ended == b.Ended && (!a.Ended || (a.WinnerId == a.AttackerId) == (b.WinnerId == b.AttackerId)) &&
            left.Random.State == right.Random.State,
            $"same exchange after switching countries or restoring a save on day {left.ElapsedDays}");
    }

    static void Mirrored(int seed, bool swapCountries)
    {
        // A staff with discretion can withdraw a formation to cover another
        // province. Give both sides the same orders to isolate battle rules.
        // Only the country swap also needs matching nation-specific modifiers.
        var left = Fixture(seed, 7, 7, equalStaff: swapCountries);
        var right = Fixture(seed, 7, 7, mirror: swapCountries, equalStaff: swapCountries);
        foreach (var unit in left.Armies.Concat(right.Armies)) unit.DirectOrder = true;
        left.ConfigureSinglePlayer(0);
        right.ConfigureSinglePlayer(swapCountries ? 0 : 1);
        var a = left.Battles.Single();
        var b = right.Battles.Single();
        while (!a.Ended && left.ElapsedDays < 180)
        {
            Day(left);
            Day(right);
            SameRound(left, a, right, b);
        }
        Check(a.Ended, "equal armies resolve the engagement");
        Console.WriteLine($"PASS {(swapCountries ? "country" : "human/AI")} swap, seed {seed}, {left.ElapsedDays} identical rounds");
    }

    static void ContactWithReserves()
    {
        foreach (var deep in new[] { false, true })
        {
            var c = Fixture(555, deep ? 70 : 7, 7, .60f, entrenchment: .85f);
            var baseline = Fixture(555, deep ? 70 : 7, 7, .60f, entrenchment: .85f);
            baseline.Defines.ReserveTempoBonus = 0f;
            var battle = c.Battles.Single();
            var control = baseline.Battles.Single();
            Day(c);
            Day(baseline);
            SameRound(c, battle, baseline, control);
            var old = c.Armies[battle.LastDefenderLine[0]].Entrenchment;
            Day(c);
            Day(baseline);
            if (!deep) SameRound(c, battle, baseline, control);
            else
            {
                var round = battle.Rounds[^1];
                var before = control.Rounds[^1];
                Check(round.AttackerDamage > before.AttackerDamage && round.DefenderDamage > before.DefenderDamage,
                    "enough supplied depth extends both sides' contact after the first day");
                Check(round.AttackerDamage <= c.Defines.MaxOrganisationDamage + .00001f &&
                      round.DefenderDamage <= c.Defines.MaxOrganisationDamage + .00001f,
                    "longer contact respects the daily damage limit");
            }
            Check(c.Armies[battle.LastDefenderLine[0]].Entrenchment < old,
                "a line trading fire cannot steadily fortify at full speed");
        }
        Console.WriteLine("PASS first exchange, shallow reserves, sustained contact, mod override and field works");
    }

    static void PausedAfterRepulse()
    {
        foreach (var mode in new[] { "staff", "direct", "line", "player", "delegated" })
        {
            var c = Fixture(730, 1, 2);
            var b = c.Battles.Single();
            c.ConfigureSinglePlayer(mode is "player" or "delegated" ? b.AttackerId : b.DefenderId);
            if (mode == "delegated")
                new SetDelegationCommand { IssuerId = b.AttackerId, Portfolio = Delegation.Command, Delegated = true }.Apply(c);
            var a = c.Armies[0];
            a.DirectOrder = mode == "direct";
            if (mode == "line") a.FrontLineId = 12;
            a.PlanActive = true;
            a.Organisation = .07f;
            FixedDamage(c, .05f);
            Day(c);
            Check(b.Ended && b.WinnerId == b.DefenderId && a.ReadyDay > c.ElapsedDays,
                "the assault broke and needs time to recover");
            Check(a.PlanActive == (mode is "direct" or "line" or "player"),
                "only an autonomous plan pauses after defeat, " + mode);
        }
        Console.WriteLine("PASS staff regroups without cancelling a player, direct or drawn plan");
    }

    static void SavedReserves()
    {
        var c = Fixture(555, 70, 7, .60f);
        c.ConfigureSinglePlayer(0);
        var b = c.Battles.Single();
        Day(c);
        var fingerprint = CampaignFingerprint.Of(c);
        var snap = BattleTelemetry.Build(c, b);
        var status = BattleReadout.Deployed(snap.Attacker, c.Defines.BattleBreakOrganisation);
        Check(snap.Attacker.InLineCount == 4 && snap.Defender.InLineCount == 4 &&
            status.ReadyReserves == 66 && status.ReadyPersonnel > 980_000 && status.LinePersonnel <= 60_000 &&
            Math.Abs(status.LineSupply - .6f) < .001f && CampaignFingerprint.Of(c) == fingerprint,
            "dossier shows the four firing units, their supply and the 66 ready reserves without side effects");
        var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "battle-depth"), "battle-depth");
        Check(saved.Success, "campaign snapshot round-trip: " + saved.Warning);
        var restored = saved.Campaign;
        restored.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        var copy = restored.Battles.Single();
        var after = BattleTelemetry.Build(restored, copy);
        Check(BattleReadout.Deployed(after.Attacker, restored.Defines.BattleBreakOrganisation) == status &&
            !BattleReadout.Assess(copy, restored.Defines.BattleBreakOrganisation).Known,
            "loaded reserves remain visible before the next forecast sample");
        for (var i = 0; i < 10; i++)
        {
            Day(c);
            Day(restored);
            SameRound(c, b, restored, copy);
        }
        Check(BattleReadout.Assess(b, c.Defines.BattleBreakOrganisation) ==
            BattleReadout.Assess(copy, restored.Defines.BattleBreakOrganisation),
            "fresh samples reconstruct the forecast independently of old presentation data");
        Console.WriteLine("PASS 70 vs 7 roster, supply and 10 post-load exchanges");
    }

    private readonly record struct Result(bool Won, float Fire, float Protection, float RearOrganisation, float DefenderRear);

    static Result Fight(int seed, string label, int attackers, float supply, float entrenchment = 0f,
        float planning = 0f, bool militia = false, int defenders = 7)
    {
        var c = Fixture(seed, attackers, defenders, supply, entrenchment, planning: planning);
        if (militia)
            foreach (var unit in c.Armies.Where(a => a.NationId == 0)) unit.TemplateId = "militia";
        var b = c.Battles.Single();
        Day(c);
        var first = b.Rounds[0];
        var rear = c.Armies[attackers - 1].Organisation;
        var defenderRear = c.Armies[attackers + defenders - 1].Organisation;
        Check((militia || b.AttackerInLine == 4) && b.DefenderInLine == 4 &&
            b.AttackerWidth <= c.Defines.CombatWidth && b.DefenderWidth <= c.Defines.CombatWidth,
            "only units fitting the front can fire");
        var maxTrade = 0f;
        while (true)
        {
            var r = b.Rounds[^1];
            float more = Math.Max(r.AttackerLosses, r.DefenderLosses);
            float less = Math.Min(r.AttackerLosses, r.DefenderLosses);
            if (less > 0) maxTrade = Math.Max(maxTrade, more / less);
            Check(more <= less * c.Defines.MaxCasualtyExchange + .01f,
                "combined front and reserve casualties respect the exchange cap");
            if (b.Ended || c.ElapsedDays >= 300) break;
            Day(c);
        }
        Check(b.Ended, "a held line still resolves");
        if (label == "open60")
            Check(c.ElapsedDays is >= 8 and <= 75,
                $"a 10:1 supplied infantry attack takes sustained contact without a season-long stalemate ({c.ElapsedDays} days)");
        var won = b.WinnerId == b.AttackerId;
        Console.WriteLine(FormattableString.Invariant($"S22 {seed} {label} fire={first.AttackerPower:F2}/{first.DefenderPower:F2} rear={rear:F4} winner={(won ? "attack" : "defence")} days={c.ElapsedDays} loss={b.AttackerLosses:F0}/{b.DefenderLosses:F0} worst_trade={maxTrade:F3}"));
        return new(won, first.AttackerPower, first.DefenderPower, rear, defenderRear);
    }

    [TestSuite("--battle-depth-only", Phase = ArmySuitePhase.PreCampaign)]
    static void Run()
    {
        int openWins = 0, underSuppliedWins = 0, militiaWins = 0;
        foreach (var seed in new[] { 1, 555, 730, 20261226 })
        {
            var small = Fight(seed, "equal60", 7, .60f);
            var open = Fight(seed, "open60", 70, .60f);
            var full = Fight(seed, "open100", 70, 1f);
            var dug = Fight(seed, "dug60", 70, .60f, .85f);
            var planned = Fight(seed, "dug60-planned", 70, .60f, .85f, 1f);
            var poor = Fight(seed, "dug15", 70, .15f, .85f);
            var militia = Fight(seed, "militia60", 70, .60f, .85f, militia: true);
            var reverse = Fight(seed, "deep-defence", 7, .60f, defenders: 70);
            Check(small.Fire == open.Fire && small.Protection == open.Protection,
                "extra reserves do not add fire to a full line");
            Check(small.RearOrganisation < open.RearOrganisation && open.RearOrganisation < 1f,
                "deep reserves share shelling and still take losses");
            Check(!reverse.Won && reverse.Fire == small.Fire && reverse.Protection == small.Protection &&
                reverse.DefenderRear > small.DefenderRear && reverse.DefenderRear < 1f,
                "frontage and reserve exposure work the same way for a deep defence");
            Check(full.Fire > open.Fire && dug.Protection > open.Protection && planned.Fire != dug.Fire,
                "supply, preparation and entrenched defence still change the exchange");
            if (open.Won) openWins++;
            if (poor.Won) underSuppliedWins++;
            if (militia.Won) militiaWins++;
            Mirrored(seed, swapCountries: false);
            Mirrored(seed, swapCountries: true);
        }
        Check(openWins > underSuppliedWins && openWins > militiaWins,
            "depth helps supplied infantry without guaranteeing victory over a prepared smaller force");
        Console.WriteLine($"PASS 10:1 attacker wins, infantry at 60% {openWins}/4, against dug-in defenders at 15% attacker supply {underSuppliedWins}/4, militia at 60% {militiaWins}/4");
        LastFormation();
        ReserveExposureOverride();
        Rotation();
        Mobilisation();
        ContactWithReserves();
        PausedAfterRepulse();
        SavedReserves();
    }
}
