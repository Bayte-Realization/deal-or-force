// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

static class WarContinuationTests
{
    [TestSuite("--war-continuation-only", IncludeInDefaultRun = false,
        Description = "Private war ledger after lost control, retained ownership, hidden fighters and unanswered terms.")]
    public static void Run()
    {
        Exercise(1619, attacker: true);
        Exercise(2024, attacker: false);
    }

    private static void Exercise(int year, bool attacker)
    {
        void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException($"FAIL war continuation {year} {detail}");
            Console.WriteLine($"PASS war continuation {year} {detail}");
        }

        var world = new Campaign(341) { ScenarioId = "continuation_fixture", Date = new(year, 1, 1) };
        var home = new Nation { Id = 0, MapIndex = 51, Name = "Harbour", Tag = "XHA", Population = 400000,
            SecededFromId = 1, WarSupport = .91f, Stability = .7f };
        var other = new Nation { Id = 1, MapIndex = 52, Name = "Valley", Tag = "XVA", Population = 500000 };
        var third = new Nation { Id = 2, MapIndex = 53, Name = "Hill", Tag = "XHI", Population = 300000 };
        world.Nations.AddRange([home, other, third]);
        var regions = new ushort[24 * 6];
        var owners = new ushort[regions.Length];
        for (int i = 0; i < regions.Length; ++i)
        {
            int column = i % 24 / 6;
            regions[i] = (ushort)(41 + column);
            owners[i] = (ushort)(column < 2 ? home.MapIndex : column == 2 ? other.MapIndex : third.MapIndex);
            if (i % 6 == 0 && i < 24)
                world.States.Add(new ScenarioState { Id = "reg" + column, Name = "Region " + column, MapIndex = regions[i],
                    NationMapIndex = owners[i], Population = 100000 });
        }
        world.AttachProvinceTopology(ProvinceTopology.Build(regions, owners, 24, 6, _ => false));
        world.ConfigureSinglePlayer(home.Id);
        world.AddHumanSeat(other.Id);
        world.Armies.Clear();
        world.Wars.Clear();
        var war = new StrategicWar { Id = 173, AttackerId = attacker ? home.Id : other.Id,
            DefenderId = attacker ? other.Id : home.Id, StartedDay = -900, CivilConflict = true };
        world.Wars.Add(war);
        world.MarkWarsChanged();
        world.Defines.RisingsFightOn = world.Defines.RisingsFightOnWithoutGround = true;
        world.Defines.GuerrillaGoToGroundEnabled = true;
        world.Defines.GuerrillaReformWeeklyChance = .35f;
        world.Defines.FactionFightOnFormations = 2;
        world.Defines.FactionFightOnSupport = .1f;
        var map = world.ProvinceMap;
        var land = Enumerable.Range(1, map.ProvinceCount).Where(p => map.ProvinceToNation[p] == home.MapIndex).ToArray();
        var foreign = Enumerable.Range(1, map.ProvinceCount).First(p => map.ProvinceToNation[p] == other.MapIndex);
        home.FightersGoneToGround[41] = 90000;
        other.FightersGoneToGround[43] = 73191;
        WarContinuation? Read(int? network = null, bool observer = false, int field = 0) =>
            WarContinuation.Read(world, war, field, observer, network);
        Check(Read() is null && Factions.FightsOnWithoutGround(world, home),
            "hypothetical ability to fight on does not mean loss of control");
        foreach (var p in land) world.SetProvinceController(p, (ushort)(map.ProvinceToState[p] == 41 ? other.MapIndex : third.MapIndex));
        var initial = Read();
        Check(initial is { Field: 0, Hidden: 90000, Possible: > 0, CanReform: true, AnswerDays: 0 } &&
            initial.Value.Owned == land.Length && initial.Value.Possible == Partisans.DetachmentsInHiding(world, home),
            "mixed occupation still leaves every title and only our own hidden fighters");
        Check(Read(field: 3)?.Field == 3, "country-wide field count includes formations on other fronts");
        world.Armies.Add(new Army { Id = 91, NationId = home.Id, Strength = .25f, ProvinceId = foreign });
        world.Armies.Add(new Army { Id = 92, NationId = other.Id, Strength = 1, ProvinceId = foreign });
        Check(WarContinuation.Read(world, war, null, false, null)?.Field == 1, "same-day change counts only our field units");
        world.Armies.Clear();
        Check(WarContinuation.Read(world, war, null, false, null)?.Field == 0, "last field unit can disappear during the day");
        Check(Read(home.Id) == initial && Read(other.Id) is null && Read(-1) is null && Read(observer: true) is null,
            "local seat only, never another human, an unassigned client or an observing screen");
        var foreignWar = new StrategicWar { Id = 174, AttackerId = third.Id, DefenderId = other.Id };
        world.Wars.Add(foreignWar);
        world.MarkWarsChanged();
        Check(WarContinuation.Read(world, foreignWar, 0, false, null) is null, "an unrelated war has no personal report");
        foreignWar.AttackerAllies.Add(home.Id);
        world.MarkWarsChanged();
        Check(WarContinuation.Read(world, foreignWar, 0, false, null)?.Owned == land.Length,
            "a coalition member can see the same country-wide report as a leader");
        world.Wars.Remove(foreignWar);
        world.MarkWarsChanged();
        home.FightersGoneToGround.Clear();
        Check(Read() is { Hidden: 0, Possible: 0, CanReform: false }, "ordinary occupation does not invent hidden forces");
        home.FightersGoneToGround[42] = 90000;
        Check(Read() is { Hidden: 90000, Possible: 0, CanReform: false },
            "a neutral holder leaves nobody able to reform there");
        home.FightersGoneToGround.Clear();
        home.FightersGoneToGround[41] = 90000;
        world.ObserverMode = true;
        Check(Read() is null, "campaign observer with a former player sees no private panel");
        world.ObserverMode = false;
        world.TakeSeat(1);
        Check(Read() is null, "changing seats on the same day does not reveal the former player's position");
        world.TakeSeat(0);
        world.SetProvinceController(foreign, (ushort)home.MapIndex);
        Check(Read() is null, "control of a foreign province also counts");
        world.DestroyedProvinces.Add(foreign);
        Check(Read()?.Owned == land.Length, "a destroyed province cannot supply control");
        world.DestroyedProvinces.Remove(foreign);
        world.SetProvinceController(foreign, (ushort)other.MapIndex);
        Check(PeaceOffers.Put(world, war, other, home, PeaceTerms.WhitePeace), "incoming offer delivered during occupation");
        var fingerprint = CampaignFingerprint.Of(world);
        Check(Read()?.AnswerDays == PeaceOffers.OfferStandsForDays && CampaignFingerprint.Of(world) == fingerprint &&
            !war.Ended && PeaceOffers.AwaitingAnswer(war, home.Id), "viewing the offer leaves it unanswered and changes nothing");
        war.PendingOfferExpiresDay = world.ElapsedDays;
        Check(Read()?.AnswerDays == 0, "expired letter is unavailable even before cleanup");
        war.PendingOfferExpiresDay += 9;
        war.PendingOfferIsWritten = true;
        war.PendingOffer = new PeaceDemand { ProposerId = other.Id, SeparateMemberId = third.Id };
        (attacker ? war.AttackerAllies : war.DefenderAllies).Add(third.Id);
        Check(Read()?.AnswerDays == 0, "a separate offer addressed to another coalition member stays private");
        war.PendingOffer.SeparateMemberId = home.Id;
        Check(Read()?.AnswerDays == 9, "a personal separate peace goes to its actual addressee");
        world.Defines.GuerrillaReformWeeklyChance = 0;
        Check(Read() is { CanReform: false, Possible: > 0 }, "disabled reform never promises a return");
        world.Defines.GuerrillaReformWeeklyChance = .35f;
        home.WarSupport = 0;
        Check(!Factions.FightsOnWithoutGround(world, home) && Read()?.Owned == land.Length,
            "ownership survives even when the no-land resistance rule does not apply");
        foreach (var p in land) map.ProvinceToNation[p] = (ushort)other.MapIndex;
        world.MarkMapChanged();
        Check(Read() is null, "no remaining title and no resistance exception cannot claim either cause");
        home.WarSupport = .91f;
        Check(Read() is { Owned: 0, Field: 0, Possible: > 0 } && Factions.FightsOnWithoutGround(world, home),
            "a genuine groundless resistance uses the live rule");
        war.Ended = true;
        Check(Read() is null, "a concluded war has no action");
    }
}
