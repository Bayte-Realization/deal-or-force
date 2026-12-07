using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// A separate peace written out like any treaty (SeparatePeace.SignWritten, 7 December 2026): the other
/// side may take ground and money from a country leaving a coalition war - Brest-Litovsk - each of its
/// countries keeping what it stands on; the country leaving may give ground to be let go, or take some; a
/// leader may leave and hand the lead on; dependencies go home with their overlord; a country may change
/// sides; a player is put the terms in writing and answers them; and the terms survive a save.
/// </summary>
public static class SeparatePeaceTreatyTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL separate peace treaty: " + text);
        _passed++;
        Console.WriteLine("PASS separate peace treaty: " + text);
    }

    [TestSuite("--separate-peace-treaty-only", Order = 2924, IncludeInDefaultRun = true,
        Description = "Separate peace as a written treaty: ground to each holder, money, leaders leaving, blocs, switching sides, offers to players, saves")]
    public static void Run()
    {
        _passed = 0;
        BrestLitovsk();
        LoyalMemberRefusesFreeExit();
        OccupiedMemberCannotWalkOffWithItsLand();
        OfferedGroundBuysTheExit();
        LeaderLeavesAndHandsTheLeadOn();
        DependenciesLeaveWithTheirOverlord();
        ChangingSides();
        PlayerAnswersWrittenTerms();
        PlayerWritesToComputer();
        WhoMayWriteWhat();
        DesperateMemberLeavesOnItsOwn();
        TermsSurviveASave();
        PlayersAreNotSignedAway();
        PlayerKeepsWhatItHolds();
        LosingLeaderPaysForItsWar();
        Console.WriteLine("separate peace treaty: " + _passed + " checks");
    }

    // ------------------------------------------------------------------ the world

    /// <summary>The 2024 world on the real map, a fresh map each time (a transfer writes the map's owners).</summary>
    static Campaign World()
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why))
            throw new Exception("FAIL separate peace treaty: the world map: " + why);
        var c = Campaign.CreateBootstrap(20261207);
        c.AttachProvinceTopology(map);
        c.Defines.SeparatePeaceEnabled = true;
        return c;
    }

    static Nation Tag(Campaign c, string tag) =>
        c.NationByTag(tag) ?? throw new Exception("FAIL separate peace treaty: no " + tag + " in the bootstrap world");

    sealed record Coalition(Campaign C, StrategicWar War, Nation Deu, Nation Hun, Nation Fra, Nation Pol, Nation Ita);

    /// <summary>Germany and Hungary against France, Poland and Italy, four hundred days in.</summary>
    static Coalition Build(int warId = 9100, Action<Campaign, Nation, Nation> before = null)
    {
        var c = World();
        var (deu, hun, fra, pol, ita) = (Tag(c, "DEU"), Tag(c, "HUN"), Tag(c, "FRA"), Tag(c, "POL"), Tag(c, "ITA"));
        before?.Invoke(c, pol, Tag(c, "LTU"));
        foreach (var nation in new[] { deu, hun, fra, pol, ita }) SovereignFinance.NormalizeAccounts(c, nation);
        var id = Math.Max(warId, c.Wars.Count == 0 ? 0 : c.Wars.Max(w => w.Id) + 7);
        id += (7 - (c.ElapsedDays + id) % 7) % 7; // the weekly review falls on today
        var war = new StrategicWar { Id = id, Name = "Test War", AttackerId = deu.Id, DefenderId = fra.Id, StartedDay = c.ElapsedDays - 400, WarScore = 40f };
        war.AttackerAllies.Add(hun.Id);
        war.DefenderAllies.Add(pol.Id);
        war.DefenderAllies.Add(ita.Id);
        c.Wars.Add(war);
        foreach (var a in war.Side(true).ToArray())
            foreach (var d in war.Side(false).ToArray())
            {
                var relation = CampaignDiplomacy.Get(c, a, d);
                relation.Stance = DiplomaticStance.AtWar;
                relation.TruceUntil = 0;
            }
        c.MarkWarsChanged();
        return new Coalition(c, war, deu, hun, fra, pol, ita);
    }

    /// <summary>Regions wholly of this country, its seat of government left out, largest first.</summary>
    static List<ScenarioState> Regions(Campaign c, Nation n)
    {
        var map = c.ProvinceMap;
        return c.StatesOf(n)
            .Where(s => s.Population > 0 && !s.Unclaimed && s.MapIndex != n.CapitalStateMapIndex)
            .Where(s => PeaceConference.ProvincesOfState(map, s.MapIndex).All(p => map.ProvinceToNation[p] == n.MapIndex))
            .Where(s => PeaceConference.ProvincesOfState(map, s.MapIndex).Count > 0)
            .OrderByDescending(s => PeaceConference.ProvincesOfState(map, s.MapIndex).Count).ThenBy(s => s.MapIndex)
            .ToList();
    }

    /// <summary>A whole region of <paramref name="n"/> on the border with <paramref name="neighbour"/>: ground a computer's treaty keeps.</summary>
    static List<int> BorderRegion(Campaign c, Nation n, Nation neighbour) =>
        Ground(c, Regions(c, n).FirstOrDefault(s => TerritorialCoherence.TouchesOwnedGround(c, neighbour, s.MapIndex))
                  ?? throw new Exception($"FAIL separate peace treaty: no region of {n.Tag} on the border with {neighbour.Tag}"));

    static List<int> Ground(Campaign c, ScenarioState s) => PeaceConference.ProvincesOfState(c.ProvinceMap, s.MapIndex);

    static void Occupy(Campaign c, StrategicWar war, IEnumerable<int> provinces, Nation by)
    {
        foreach (var province in provinces)
        {
            if (!war.OriginalController.ContainsKey(province)) war.OriginalController[province] = c.ProvinceController[province];
            c.ProvinceController[province] = (ushort)by.MapIndex;
            c.ProvinceOccupation[province] = 1f;
        }
    }

    static bool OwnedBy(Campaign c, IEnumerable<int> provinces, Nation n) =>
        provinces.All(p => c.ProvinceMap.ProvinceToNation[p] == n.MapIndex);

    static PeaceDemand Separate(StrategicWar war, Nation proposer, Nation member) =>
        new() { WarId = war.Id, ProposerId = proposer.Id, SeparateMemberId = member.Id };

    // ------------------------------------------------------------------ the cases

    static void BrestLitovsk()
    {
        var (c, war, deu, hun, fra, pol, ita) = Build();
        // The player writes it, as the owner asked: a computer's own draft is shaped further (PeaceShape).
        c.ConfigureSinglePlayer(deu.Id);
        var regions = Regions(c, pol);
        Check(regions.Count >= 3, $"Poland has whole regions to give ({regions.Count})");
        var (west, south, unheld) = (Ground(c, regions[0]), Ground(c, regions[1]), Ground(c, regions[2]));
        Occupy(c, war, west, deu);
        Occupy(c, war, south, hun);
        var demand = Separate(war, deu, pol);
        demand.Reparations = true;
        foreach (var province in west.Concat(south).Concat(unheld)) demand.Provinces.Add(province);
        pol.Treasury = 50f;
        var (polTreasury, deuTreasury) = (pol.Treasury, deu.Treasury);

        var receivers = SeparatePeace.Receivers(c, war, SeparatePeace.Round(c, war, demand));
        Check(west.All(p => receivers.GetValueOrDefault(p) == deu.Id), "ground Germany stands on goes to Germany");
        Check(south.All(p => receivers.GetValueOrDefault(p) == hun.Id), "ground Hungary stands on goes to Hungary, not to the leader who wrote the treaty");
        Check(unheld.All(p => receivers.GetValueOrDefault(p) == deu.Id), "ground nobody stands on goes to the beneficiary");
        Check(SeparatePeace.Describe(c, war, demand).Contains(hun.DisplayName), "the written terms name every receiver");

        Check(SeparatePeace.SignWritten(c, war, demand, checkWillingness: false), "the treaty is signed: " + war.LastNegotiation);
        Check(OwnedBy(c, west, deu) && OwnedBy(c, unheld, deu), "Germany owns what it held and what it was given");
        Check(OwnedBy(c, south, hun), "Hungary owns what it held");
        Check(pol.Treasury < polTreasury - 0.01f && deu.Treasury > deuTreasury + 0.01f,
            $"Poland paid Germany ({polTreasury:0.##} -> {pol.Treasury:0.##})");
        Check(!war.Involves(pol.Id) && !war.Ended && war.Involves(fra.Id) && war.Involves(ita.Id) && war.Involves(hun.Id),
            "Poland is out, and the war goes on without it");
        Check(CampaignDiplomacy.Get(c, pol.Id, deu.Id).Stance == DiplomaticStance.Truce &&
              CampaignDiplomacy.Get(c, pol.Id, hun.Id).Stance == DiplomaticStance.Truce, "a truce with every country of the other side");
        var record = war.SeparatePeaces.SingleOrDefault();
        Check(record is not null && record.ProvincesCeded == west.Count + south.Count + unheld.Count && record.Terms == SeparatePeaceTerms.Concede,
            $"the record counts the ceded ground ({record?.ProvincesCeded})");
        Check(record is not null && record.Summary.Contains(deu.DisplayName) && record.Summary.Contains(hun.DisplayName),
            "the record says who took what: " + record?.Summary);
    }

    static void LoyalMemberRefusesFreeExit()
    {
        var (c, war, deu, _, _, pol, _) = Build();
        war.StartedDay = c.ElapsedDays - 90;
        war.WarScore = -20f;
        pol.WarSupport = 1f;
        var exit = Separate(war, deu, pol);
        var balance = SeparatePeace.MemberBalance(c, war, SeparatePeace.Round(c, war, exit));
        Check(balance < 0f, $"a country that believes in the war has no wish to leave it ({balance:0.0})");
        Check(SeparatePeace.BlockReason(c, war, exit).Length > 0, "so it refuses to be let go for nothing");
        Check(SeparatePeace.BlockReason(c, war, exit, checkWillingness: false).Length == 0, "the treaty itself is valid");
        Check(!SeparatePeace.SignWritten(c, war, exit) && war.Involves(pol.Id), "and Poland stays in the war");
    }

    static void OccupiedMemberCannotWalkOffWithItsLand()
    {
        var (c, war, deu, _, _, pol, _) = Build();
        war.StartedDay = c.ElapsedDays - 90;
        float White() => SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, SeparatePeace.Draft(c, war, pol.Id, SeparatePeaceTerms.WhiteExit)));
        var free = White();
        foreach (var region in Regions(c, pol))
        {
            if (White() < -5f) break;
            Occupy(c, war, Ground(c, region), deu);
        }
        var share = SeparatePeace.OccupiedShare(c, war, pol);
        Check(share > 0f && White() < 0f, $"Germany stands on {share:P0} of Poland");
        var occupied = SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, SeparatePeace.Draft(c, war, pol.Id, SeparatePeaceTerms.WhiteExit)));
        Check(occupied <= free - share * c.Defines.SeparatePeaceHoldExpectation + 0.01f,
            $"leaving on the old lines is worth less to Germany the more of Poland it holds ({free:0.0} -> {occupied:0.0})");
        Check(SeparatePeace.Acceptance(c, war, pol.Id, SeparatePeaceTerms.WhiteExit) < 50f,
            "an occupied country is not let go with its land back");
        var concede = SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, SeparatePeace.Draft(c, war, pol.Id, SeparatePeaceTerms.Concede)));
        Check(concede > occupied && SeparatePeace.Acceptance(c, war, pol.Id, SeparatePeaceTerms.Concede) >= 50f,
            $"giving up the ground Germany stands on is what buys the exit ({concede:0.0})");
    }

    static void OfferedGroundBuysTheExit()
    {
        var (c, war, deu, _, _, pol, _) = Build();
        war.StartedDay = c.ElapsedDays - 90;
        var regions = Regions(c, pol);
        var held = new List<int>();
        var exit = Separate(war, pol, pol);
        var taken = 0;
        foreach (var region in regions.Take(regions.Count - 2))
        {
            if (SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, exit)) < -5f) break;
            var ground = Ground(c, region);
            Occupy(c, war, ground, deu);
            held.AddRange(ground);
            taken++;
        }
        var before = SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, exit));
        Check(before < 0f, $"with {taken} regions held, an exit on the old lines is refused ({before:0.0})");
        var offered = new List<int>();
        foreach (var region in regions.Skip(taken).Reverse())
        {
            if (SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, exit)) >= 0f) break;
            foreach (var province in Ground(c, region)) { exit.OfferProvinces.Add(province); offered.Add(province); }
        }
        var after = SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, exit));
        Check(offered.Count > 0 && after > before, $"offering its own regions raises Germany's answer ({before:0.0} -> {after:0.0})");
        if (after < 0f) { exit.OfferReparations = true; pol.Treasury = Math.Max(pol.Treasury, 20f); }
        var block = SeparatePeace.BlockReason(c, war, exit);
        Check(block.Length == 0, "with enough given, Germany signs: " + block);
        Check(SeparatePeace.SignWritten(c, war, exit), "the treaty is signed: " + war.LastNegotiation);
        Check(OwnedBy(c, offered, deu), "the regions offered are Germany's");
        Check(held.All(p => c.ProvinceController[p] == pol.MapIndex) && OwnedBy(c, held, pol),
            "the occupied ground Poland did not give goes back to it");
    }

    static void LeaderLeavesAndHandsTheLeadOn()
    {
        var (c, war, deu, hun, fra, pol, ita) = Build();
        war.ClaimedStateMapIndex = Regions(c, fra).FirstOrDefault()?.MapIndex ?? -1;
        var divisions = new Dictionary<int, float>();
        foreach (var army in c.Armies) divisions[army.NationId] = divisions.GetValueOrDefault(army.NationId) + army.Divisions;
        var expected = new[] { pol, ita }
            .OrderByDescending(n => divisions.GetValueOrDefault(n.Id)).ThenByDescending(n => n.Population).ThenBy(n => n.Id).First();
        Check(SeparatePeace.Refusal(c, war, fra.Id).Length == 0, "a leader may leave when somebody on its side carries the war on");
        SeparatePeace.Offer(c, war, fra, pol, SeparatePeaceTerms.WhiteExit, fromMember: true);
        Check(c.PendingEvents.Any(item => item.Options.Any(option => option.SeparatePeaceWarId == war.Id)), "Poland's request waits on France");
        // Italy asking Germany to let it go has nothing to do with France's leaving.
        SeparatePeace.Offer(c, war, deu, ita, SeparatePeaceTerms.WhiteExit, fromMember: true);
        Check(SeparatePeace.Successor(c, war, fra.Id) == expected.Id, $"the strongest member left takes the lead ({expected.Tag})");
        Check(SeparatePeace.SignWritten(c, war, Separate(war, fra, fra), checkWillingness: false), "France makes its own peace: " + war.LastNegotiation);
        Check(war.DefenderId == expected.Id && !war.DefenderAllies.Contains(expected.Id) && !war.Involves(fra.Id) && !war.Ended,
            $"{expected.Tag} leads the war on and France is out of it");
        Check(war.ClaimedStateMapIndex == -1, "the war goal over France's ground went with France");
        Check(!c.PendingEvents.Any(item => item.NationId == fra.Id && item.Options.Any(option => option.SeparatePeaceWarId == war.Id)),
            "a request put to the old leader is withdrawn: the new one agreed to nothing");
        Check(c.PendingEvents.Any(item => item.NationId == deu.Id && item.Options.Any(option => option.SeparatePeaceMemberId == ita.Id)),
            "and a request that never involved it still waits on Germany");
        var turncoat = Separate(war, deu, deu);
        turncoat.SwitchSides = true;
        Check(SeparatePeace.BlockReason(c, war, turncoat, checkWillingness: false).Length > 0, "a war's leader does not change sides in its own war");
        Check(war.Involves(pol.Id) && war.Involves(ita.Id) && war.Involves(deu.Id) && war.Involves(hun.Id), "everybody else is still fighting");

        var lone = new StrategicWar { Id = war.Id + 7, AttackerId = deu.Id, DefenderId = Tag(c, "BEL").Id, StartedDay = c.ElapsedDays - 400 };
        c.Wars.Add(lone);
        Check(SeparatePeace.Refusal(c, lone, lone.DefenderId).Length > 0, "a leader with nobody beside it ends its war with a peace for the whole side");
        war.CivilConflict = true;
        Check(SeparatePeace.Refusal(c, war, war.DefenderId).Length > 0, "and a civil war's leaders never leave it alone");
    }

    static void DependenciesLeaveWithTheirOverlord()
    {
        var (c, war, deu, _, _, pol, _) = Build(before: (c, pol, ltu) =>
        {
            if (!SubjectSystem.Subjugate(c, pol, ltu, "puppet", out var why))
                throw new Exception("FAIL separate peace treaty: Lithuania made a Polish puppet: " + why);
        });
        var ltu = Tag(c, "LTU");
        war.DefenderAllies.Add(ltu.Id);
        c.ConfigureSinglePlayer(deu.Id); // a player's border is signed as drawn
        Check(SeparatePeace.Bloc(c, war, pol.Id).SequenceEqual(new[] { pol.Id, ltu.Id }), "Poland's puppet is in its bloc");
        Check(SeparatePeace.Refusal(c, war, ltu.Id).Length > 0, "the puppet cannot leave on its own");
        var ground = Regions(c, ltu).FirstOrDefault();
        var demand = Separate(war, deu, pol);
        if (ground is not null) foreach (var province in Ground(c, ground)) demand.Provinces.Add(province);
        Check(SeparatePeace.BlockReason(c, war, demand, checkWillingness: false).Length == 0, "the puppet's ground may be written into Poland's treaty");
        Check(SeparatePeace.SignWritten(c, war, demand, checkWillingness: false), "Poland signs: " + war.LastNegotiation);
        Check(!war.Involves(pol.Id) && !war.Involves(ltu.Id), "and the puppet goes home with it");
        Check(ground is null || OwnedBy(c, Ground(c, ground), deu), "the puppet's region it gave up is Germany's");
    }

    static void ChangingSides()
    {
        var (c, war, deu, _, fra, pol, _) = Build();
        var turn = Separate(war, pol, pol);
        turn.SwitchSides = true;
        var plain = SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, Separate(war, pol, pol)));
        var switching = SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, turn));
        Check(switching > plain, $"a country that turns on its allies is worth more to the side it joins ({plain:0.0} -> {switching:0.0})");
        Check(SeparatePeace.SignWritten(c, war, turn, checkWillingness: false), "Poland changes sides: " + war.LastNegotiation);
        Check(war.IsAttacking(pol.Id) && war.Opposes(pol.Id, fra.Id) && !war.Opposes(pol.Id, deu.Id), "it fights beside Germany against France");
        Check(war.SeparatePeaces.Single().SwitchedSides, "the record says it changed sides");
        Check(war.SeparatePeaces.Single().Summary.Contains("changed sides"), "and its sentence says so: " + war.SeparatePeaces.Single().Summary);
        Check(war.SeparatePeaces.Single().SummaryLanguage == Loc.Language, "the sentence remembers the language it was written in");
        war.CivilConflict = true;
        var ita = Tag(c, "ITA");
        var again = Separate(war, ita, ita);
        again.SwitchSides = true;
        Check(SeparatePeace.BlockReason(c, war, again, checkWillingness: false).Length > 0, "nobody changes sides in a civil war");
    }

    static void PlayerAnswersWrittenTerms()
    {
        var (c, war, deu, _, fra, pol, _) = Build();
        c.ConfigureSinglePlayer(pol.Id);
        var region = BorderRegion(c, pol, deu);
        Occupy(c, war, region, deu);
        var demand = Separate(war, deu, pol);
        foreach (var province in region) demand.Provinces.Add(province);
        Check(PeaceOffers.Put(c, war, deu, pol, demand), "Germany puts written terms to the Polish player");
        Check(war.PendingOffer is { IsSeparate: true } && war.PendingOfferIsWritten, "the offer is a separate peace in writing");
        Check(PeaceOffers.AwaitingAnswer(war, pol.Id) && !PeaceOffers.AwaitingAnswer(war, fra.Id),
            "it waits on Poland, not on France");
        Check(PeaceOffers.Describe(c, war).Contains(deu.DisplayName), "the letter says who takes what");
        Check(war.PendingOffer.Provinces.Count == region.Count, $"the border offered is the one drawn ({war.PendingOffer.Provinces.Count}/{region.Count})");
        new AnswerPeaceOfferCommand { IssuerId = pol.Id, WarId = war.Id, Accept = true }.Apply(c);
        Check(!war.Involves(pol.Id) && OwnedBy(c, region, deu) && war.PendingOfferFromId < 0,
            $"the player signs: Poland is out and Germany keeps what it held ({war.LastNegotiation})");
    }

    static void PlayerWritesToComputer()
    {
        var (c, war, deu, _, _, pol, _) = Build();
        c.ConfigureSinglePlayer(pol.Id);
        var exit = Separate(war, pol, pol);
        var regions = Regions(c, pol);
        foreach (var region in regions.Take(Math.Max(1, regions.Count - 1)))
        {
            if (SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, exit)) >= 5f) break;
            foreach (var province in Ground(c, region)) exit.OfferProvinces.Add(province);
        }
        var command = BilateralPeaceCommand.From(exit);
        Check(command.SeparateMemberId == pol.Id, "the command carries the country leaving");
        command.Apply(c);
        Check(command.Delivered && !war.Involves(pol.Id), "the computer's leader signs a separate peace that is worth it: " + command.Note);
    }

    static void WhoMayWriteWhat()
    {
        var (c, war, deu, hun, fra, pol, ita) = Build();
        var dictate = Separate(war, pol, pol);
        dictate.Subjugate = "puppet";
        Check(SeparatePeace.BlockReason(c, war, dictate, checkWillingness: false).Length > 0,
            "a country leaving cannot make the other side its subject");
        Check(SeparatePeace.BlockReason(c, war, Separate(war, ita, pol), checkWillingness: false).Length > 0,
            "an ally cannot write somebody else's separate peace");
        Check(SeparatePeace.BlockReason(c, war, Separate(war, hun, pol), checkWillingness: false).Length > 0,
            "the other side speaks through its leader");
        var claims = Separate(war, pol, pol);
        claims.OfferDropClaims = true;
        Check(SeparatePeace.BlockReason(c, war, claims, checkWillingness: false).Length > 0,
            "a separate peace leaves the war's claims to those who fight on");
        var stray = Separate(war, deu, pol);
        foreach (var province in Ground(c, Regions(c, fra)[0])) stray.Provinces.Add(province);
        Check(SeparatePeace.BlockReason(c, war, stray, checkWillingness: false).Length > 0,
            "France's ground is not Poland's to give");
        var vichy = Separate(war, deu, pol);
        vichy.Subjugate = "puppet";
        Check(SeparatePeace.BlockReason(c, war, vichy, checkWillingness: false).Length == 0, "the other side may make the country leaving its subject");
        Check(SeparatePeace.SignWritten(c, war, vichy, checkWillingness: false) && pol.AnswersTo(deu.Id) && !war.Ended,
            "Poland leaves the war answering to Germany, and the war goes on");
    }

    static void DesperateMemberLeavesOnItsOwn()
    {
        var (c, war, deu, _, _, pol, _) = Build();
        war.WarScore = 90f;
        pol.WarSupport = 0f;
        pol.Treasury = -1f;
        foreach (var region in Regions(c, pol).Take(4)) Occupy(c, war, Ground(c, region), deu);
        c.StepOpensNewDay = true;
        Check((c.ElapsedDays + war.Id) % 7 == 0, "the weekly review falls today");
        Check(SeparatePeace.Wish(c, war, pol) >= c.Defines.SeparatePeaceAiThreshold, $"Poland wants out ({SeparatePeace.Wish(c, war, pol):0})");
        foreach (var _ in SeparatePeace.TickStages(c)) { }
        Check(!war.Involves(pol.Id) && war.SeparatePeaces.Any(left => left.NationId == pol.Id),
            "a desperate country nobody plays makes its separate peace by itself");
        var demands = SeparatePeace.Demands(c, war, pol.Id, deu.Id).ToList();
        Check(demands.Count == 0, "and once out, nobody writes it terms");
    }

    static void PlayersAreNotSignedAway()
    {
        // A dependency a person plays stays when its overlord makes a separate peace.
        var (c, war, deu, hun, _, pol, _) = Build(before: (c, pol, ltu) =>
        {
            if (!SubjectSystem.Subjugate(c, pol, ltu, "puppet", out var why))
                throw new Exception("FAIL separate peace treaty: Lithuania made a Polish puppet: " + why);
        });
        var ltu = Tag(c, "LTU");
        war.DefenderAllies.Add(ltu.Id);
        c.ConfigureSinglePlayer(ltu.Id);
        Check(SeparatePeace.Bloc(c, war, pol.Id).SequenceEqual(new[] { pol.Id }), "a puppet a person plays is not in its overlord's bloc");
        var region = Regions(c, ltu).FirstOrDefault();
        if (region is not null)
        {
            var grab = Separate(war, deu, pol);
            foreach (var province in Ground(c, region)) grab.Provinces.Add(province);
            Check(SeparatePeace.BlockReason(c, war, grab, checkWillingness: false).Length > 0, "and its ground cannot be written into the overlord's treaty");
        }
        var turn = Separate(war, pol, pol);
        turn.SwitchSides = true;
        Check(SeparatePeace.BlockReason(c, war, turn, checkWillingness: false).Length > 0,
            "Poland cannot change sides while its puppet, a player, would stay and fight it");
        Check(SeparatePeace.SignWritten(c, war, Separate(war, deu, pol), checkWillingness: false), "Poland makes its separate peace: " + war.LastNegotiation);
        Check(!war.Involves(pol.Id) && war.Involves(ltu.Id), "the player's puppet is still in the war, and now decides for itself");
        Check(SeparatePeace.Refusal(c, war, ltu.Id).Length == 0, "with its overlord gone it may make its own peace");

        // A country leaving takes nothing from a player who is not at the table, and nothing whole.
        c.ConfigureSinglePlayer(ltu.Id);
        c.AddHumanSeat(hun.Id);
        var ally = Tag(c, "ITA");
        var fromHungary = Separate(war, ally, ally);
        foreach (var province in Ground(c, Regions(c, hun)[0])) fromHungary.Provinces.Add(province);
        var refused = SeparatePeace.BlockReason(c, war, fromHungary, checkWillingness: false);
        Check(refused.Contains(hun.DisplayName), "Italy cannot take ground of Hungary, which a person plays: " + refused);
        c.AddHumanSeat(ally.Id); // a player's border is signed as drawn, so the whole of Germany stays in it
        var wholeLeader = Separate(war, ally, ally);
        for (var province = 1; province <= c.ProvinceMap.ProvinceCount; province++)
            if (c.ProvinceMap.ProvinceToNation[province] == deu.MapIndex) wholeLeader.Provinces.Add(province);
        Check(SeparatePeace.BlockReason(c, war, wholeLeader, checkWillingness: false).Length > 0,
            "and no country leaving takes the whole of a country that fights on");
    }

    static void PlayerKeepsWhatItHolds()
    {
        var (c, war, deu, hun, _, pol, _) = Build();
        c.ConfigureSinglePlayer(hun.Id);
        var region = Ground(c, Regions(c, pol)[0]);
        Occupy(c, war, region, hun);
        var concede = SeparatePeace.Draft(c, war, pol.Id, SeparatePeaceTerms.Concede);
        var receivers = SeparatePeace.Receivers(c, war, concede);
        Check(region.All(p => receivers.GetValueOrDefault(p) == hun.Id),
            "ground the Hungarian player stands on stays Hungary's when Poland concedes to Germany");
    }

    static void LosingLeaderPaysForItsWar()
    {
        var (c, war, deu, _, _, _, _) = Build();
        float WalkOut() => SeparatePeace.OtherSideBalance(c, war, SeparatePeace.Round(c, war, Separate(war, deu, deu)));
        war.WarScore = -60f;
        var losing = WalkOut();
        war.WarScore = 60f;
        var winning = WalkOut();
        Check(losing < 0f, $"a war leader losing on the score cannot walk out on the old lines ({losing:0.0})");
        Check(winning > losing + 60f, $"one winning it is let go gladly ({winning:0.0})");
        war.WarScore = -60f;
        Check(SeparatePeace.Acceptance(c, war, deu.Id, SeparatePeaceTerms.WhiteExit) < 50f, "so the standing exit is refused too");
    }

    static void TermsSurviveASave()
    {
        var (c, war, deu, _, _, pol, _) = Build();
        c.ConfigureSinglePlayer(pol.Id);
        var region = BorderRegion(c, pol, deu);
        Occupy(c, war, region, deu);
        var demand = Separate(war, deu, pol);
        demand.SwitchSides = true;
        foreach (var province in region) demand.Provinces.Add(province);
        Check(PeaceOffers.Put(c, war, deu, pol, demand), "a written separate offer is on the table");
        war.SeparatePeaces.Add(new SeparatePeaceRecord { NationId = 1, WithId = 2, Day = 3, ProvincesGained = 4, Summary = "Kept in the save." });
        var folder = Path.Combine(Path.GetTempPath(), "dof-separate-peace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            SaveSystem.Save(folder, "separate", c, "");
            var loaded = SaveSystem.Load(folder, "separate", "");
            Check(loaded.Success, "the campaign saves and opens: " + loaded.Warning);
            var again = loaded.Campaign.Wars.Single(w => w.Id == war.Id);
            Check(again.PendingOffer is { SeparateMemberId: var member, SwitchSides: true } && member == pol.Id,
                "the country leaving and the change of sides survive the save");
            Check(again.SeparatePeaces.Any(left => left.Summary == "Kept in the save." && left.ProvincesGained == 4),
                "the record's summary and gained ground survive the save");
            Check(PeaceOffers.AwaitingAnswer(again, pol.Id), "and the offer still waits on the player");
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }
}
