using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class AssaultFrontageTests
{
    [TestSuite("--assault-frontage-only", IncludeInDefaultRun = false,
        Description = "Check direct-order opening lines against the first battle day, privacy and relief.")]
    public static void Run()
    {
        TwoFronts();
        OwnFormationsOnly();
        TwoApproaches();
        WidthAndBreak();
        Check(!ReplacementArrived(4, 0f) && ReplacementArrived(4, 1f),
            "With the same battle roll, better reconnaissance should bring the reserve in sooner.");
        Console.WriteLine("PASS opening frontage, privacy, rotation and relief");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    // Provinces in the 3 × 2 fixture. Main faces both ridges. Flank can only reach Wide.
    private enum Site { Rear = 1, Main, Narrow, Flank, Wide, Exit }

    private static void TwoFronts()
    {
        var world = Field(42);
        Unit(world, 20, Site.Narrow);
        Unit(world, 21, Site.Wide);
        var left = Enumerable.Range(1, 8).Select(id => Unit(world, id, Site.Main)).ToArray();
        var right = Enumerable.Range(11, 8).Select(id => Unit(world, id, Site.Main)).ToArray();
        left[7].Organisation = world.Defines.BattleBreakOrganisation;
        left[6].DirectOrder = false;
        left[6].SupplyLevel = .1f;
        var before = CampaignFingerprint.Of(world);
        var random = world.Random.State;
        var narrow = Warfare.PreviewAssault(world, (int)Site.Narrow, left.Reverse().ToArray());
        var wide = Warfare.PreviewAssault(world, (int)Site.Wide, right);
        Check(random == world.Random.State, "A preview cannot draw from the campaign RNG.");
        Check(before == CampaignFingerprint.Of(world), "Preview changed orders, units or world state.");
        Check(narrow.Line.Count == 2 && wide.Line.Count == 6, "Expected two slots on narrow ground and six on wide ground.");
        Check(narrow.Reserve.Single(x => x.ArmyId == 7).AboveBreak,
            "A fresh direct order overrides the paused plan and the automatic supply floor.");
        Check(!narrow.Reserve.Single(x => x.ArmyId == 8).AboveBreak,
            "Do not present a broken division as a ready replacement.");
        Check(narrow.ReinforcementMayBeDelayed && wide.ReinforcementMayBeDelayed,
            "Both forecasts should warn that later relief depends on coordination.");
        foreach (var army in left) Attack(world, army, Site.Narrow);
        foreach (var army in right) Attack(world, army, Site.Wide);
        Round(world);
        CheckOpening(world, (int)Site.Narrow, narrow);
        CheckOpening(world, (int)Site.Wide, wide);
    }

    private static void CheckOpening(Campaign world, int target, AssaultFrontage estimate)
    {
        var battle = world.Battles.Single(b => b.ProvinceId == target);
        Check(battle.LastAttackerLine.SequenceEqual(estimate.Line.Select(x => x.ArmyId)),
            $"Opening line at {target} differs from the preview.");
        var reserve = battle.Attackers.Except(battle.LastAttackerLine).OrderBy(id => id);
        Check(reserve.SequenceEqual(estimate.Reserve.Select(x => x.ArmyId).OrderBy(id => id)),
            $"Opening reserves at {target} differ from the preview.");
        Check(BattleTelemetry.Build(world, battle).Attacker.WidthLimit == estimate.WidthLimit,
            $"The battle dossier reports different space for the attacking line at {target}.");
        Check(battle.AttackerWidth == estimate.LineWidth && battle.LastAttackDirections == estimate.Directions,
            $"Wrong occupied width or approach count at {target}.");
    }

    private static void OwnFormationsOnly()
    {
        var world = Field(13);
        var live = Unit(world, 1, Site.Main);
        var foreign = Unit(world, 2, Site.Wide);
        var stale = new Army { Id = live.Id, NationId = live.NationId };
        Check(Warfare.PreviewAssault(world, (int)Site.Wide, new[] { foreign, stale }) is null,
            "A foreign unit and a stale reference cannot reveal a formation.");
        var recovering = Unit(world, 3, Site.Main);
        recovering.ReadyDay = 7;
        var cut = Unit(world, 4, Site.Main);
        cut.CutOff = true;
        cut.DaysCutOff = Math.Max(1, world.Defines.SupplyCutoffDays);
        var busy = Unit(world, 5, Site.Main);
        busy.BattleId = 12;
        var embarked = Unit(world, 6, Site.Main);
        embarked.EmbarkedFleetId = 2;
        var distant = Unit(world, 7, Site.Rear);
        var selection = new[] { live, live, stale, foreign, recovering, cut, busy, embarked, distant };
        var first = Warfare.PreviewAssault(world, (int)Site.Wide, selection);
        Check(first.Line.Single().ArmyId == live.Id && first.Reserve.Count == 0,
            "Count a live formation once. Do not treat unavailable units as reserves.");
        Check(first.Waiting.SequenceEqual(new[] { 3, 4, 5, 6, 7 }), "Separate unavailable units from the fighting group.");
        world.Armies.Remove(foreign);
        var empty = Warfare.PreviewAssault(world, (int)Site.Wide, selection);
        Check(first.Line.SequenceEqual(empty.Line) && first.Reserve.SequenceEqual(empty.Reserve) &&
              first.Waiting.SequenceEqual(empty.Waiting), "The forecast must not reveal whether the target is occupied.");
        ConfirmDetached(world, selection, live, first);
        Check(Warfare.PreviewAssault(world, 0, selection) is null, "Reject unknown terrain.");
        world.ObserverMode = true;
        Check(Warfare.PreviewAssault(world, (int)Site.Wide, selection) is null, "Observers do not command a former seat.");
    }

    private static void ConfirmDetached(Campaign world, Army[] selection, Army live, AssaultFrontage first)
    {
        live.Personnel--;
        var next = Warfare.PreviewAssault(world, (int)Site.Wide, selection);
        Check(first.Line[0].Personnel == 10_000 && next.Line[0].Personnel == 9_999,
            "The returned entries should remain unchanged as the army changes.");
    }

    private static void TwoApproaches()
    {
        var world = Field(1);
        var troops = new[] { Unit(world, 1, Site.Main), Unit(world, 2, Site.Flank) };
        Unit(world, 3, Site.Wide);
        var flanking = Warfare.PreviewAssault(world, (int)Site.Wide, troops);
        int limit = world.Defines.MaxAttackDirections;
        world.Defines.MaxAttackDirections = 1;
        var capped = Warfare.PreviewAssault(world, (int)Site.Wide, troops);
        Check(flanking.Directions == 2 && flanking.WidthLimit > capped.WidthLimit, "Count distinct approaches up to the cap.");
        world.Defines.MaxAttackDirections = limit;
        foreach (var army in troops) Attack(world, army, Site.Wide);
        Round(world);
        CheckOpening(world, (int)Site.Wide, flanking);
    }

    private static void WidthAndBreak()
    {
        var world = Field(1);
        var first = Unit(world, 1, Site.Main);
        var second = Unit(world, 2, Site.Flank);
        var troops = new[] { first, second };
        first.Divisions = 8;
        var oversized = Warfare.PreviewAssault(world, (int)Site.Wide, troops);
        Check(oversized.Line.Single().ArmyId == first.Id && oversized.LineWidth > oversized.WidthLimit,
            "The first formation can hold a province even when oversized.");
        first.Organisation = second.Organisation = world.Defines.BattleBreakOrganisation;
        var spent = Warfare.PreviewAssault(world, (int)Site.Wide, troops);
        Check(!spent.Line.Single().AboveBreak && !spent.ReinforcementMayBeDelayed,
            "A spent fallback in the battle record must not look like a functioning line or a ready reinforcement.");
    }

    private static bool ReplacementArrived(int seed, float recon)
    {
        var world = Field(seed);
        Unit(world, 20, Site.Narrow);
        var broken = Unit(world, 1, Site.Main);
        var holding = Unit(world, 2, Site.Main);
        var reserve = Unit(world, 3, Site.Main);
        Attack(world, broken, Site.Narrow);
        Attack(world, holding, Site.Narrow);
        Attack(world, reserve, Site.Narrow);
        Round(world);
        var battle = world.Battles.Single();
        Check(battle.LastAttackerLine.SequenceEqual(new[] { 1, 2 }), "Two equal divisions hold by ID on day one.");
        broken.Organisation = 0;
        holding.Organisation = .6f;
        reserve.Recon = recon;
        Round(world);
        Check(battle.LastAttackerLine[0] == holding.Id && !battle.LastAttackerLine.Contains(broken.Id),
            "An unbroken line holds priority even against a stronger replacement.");
        return battle.LastAttackerLine.Contains(reserve.Id);
    }

    private static void Attack(Campaign world, Army army, Site target)
    {
        var order = new MoveArmyCommand { IssuerId = world.Player.Id, ArmyId = army.Id, TargetProvinceId = (int)target };
        order.Apply(world);
        if (order.Result != ArmyMoveResult.AttackIssued)
            throw new InvalidOperationException($"Formation {army.Id} could not attack {target}: {order.Result}.");
    }

    private static void Round(Campaign world)
    {
        world.Date.Advance();
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(world, world.ElapsedHours + 24);
        Warfare.Tick(world);
    }

    private static Campaign Field(int seed)
    {
        var world = new Campaign(seed) { ScenarioId = "frontage-fixture" };
        var attacker = Country(0, "ZZX");
        var defender = Country(1, "ZZY");
        world.Nations.Add(attacker);
        world.Nations.Add(defender);
        ushort red = (ushort)attacker.MapIndex, blue = (ushort)defender.MapIndex;
        world.States.Add(new ScenarioState { Id = "entry", MapIndex = 10, NationMapIndex = red, Population = 5_000_000 });
        world.States.Add(new ScenarioState { Id = "front", MapIndex = 20, NationMapIndex = blue, Population = 5_000_000 });
        world.InvalidateStateIndex();
        // 2 and 4 face 5, with a way out to 6 for its defenders.
        var map = ProvinceTopology.FromColorRaster(
            new ushort[] { 10, 10, 20, 10, 20, 20 }, new ushort[] { red, red, blue, red, blue, blue },
            3, 2, new RgbDataMap(3, 2, new byte[] { 0,0,1, 0,0,2, 0,0,3, 0,0,4, 0,0,5, 0,0,6 }),
            Enumerable.Range(1, 6).ToDictionary(id => id));
        var plains = TerrainCatalog.Get("plains");
        var rgb = new[] { (byte)(plains.Color >> 16), (byte)(plains.Color >> 8), (byte)plains.Color };
        map.AttachTerrain(new RgbDataMap(3, 2, Enumerable.Repeat(rgb, 6).SelectMany(pixel => pixel).ToArray()));
        map.TerrainByProvince[(int)Site.Narrow] = plains with { CombatWidth = .5f };
        map.TerrainByProvince[(int)Site.Wide] = plains with { CombatWidth = 1.5f };
        world.AttachProvinceTopology(map);
        world.SetPlayer(attacker.Id);
        world.AddHumanSeat(defender.Id);
        world.Wars.Add(new StrategicWar { Id = 1, Name = "Frontage", AttackerId = attacker.Id, DefenderId = defender.Id });
        return world;
    }

    private static Nation Country(int id, string tag) => new Nation
    {
        Id = id, MapIndex = id + 1, Name = tag, Tag = tag, Population = 20_000_000, IsHuman = true,
        Gdp = 500f, Treasury = 50f, Stability = .8f, OutputScale = 1f
    };

    private static Army Unit(Campaign world, int id, Site site)
    {
        bool defender = site is Site.Narrow or Site.Wide;
        var army = new Army
        {
            Id = id, NationId = defender ? world.Wars[0].DefenderId : world.Player.Id,
            ProvinceId = (int)site, StateMapIndex = defender ? 20 : 10,
            TemplateId = "line_infantry", Personnel = 10_000, MaxPersonnel = 10_000, Divisions = 1f,
            Strength = 1f, Equipment = 1f, Organisation = 1f, Cohesion = 1f, SupplyLevel = 1f, DirectOrder = true,
            AssignedWarId = 1, PlanActive = false, OrderKind = ArmyOrder.DefendFront
        };
        world.Armies.Add(army);
        return army;
    }
}
