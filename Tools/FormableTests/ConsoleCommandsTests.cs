using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using DealOrForce;
using DealOrForce.Simulation;

/// <summary>
/// The console's newer commands (7 December 2026), run the way the console runs them - through
/// the command table, on a bootstrap world over the real map: what the inspection commands say,
/// what each cheat changes and nothing more, that a network game refuses every cheat and leaves
/// the world as it was, that the same cheats on the same world leave the same world, and that
/// every sentence they print has an English and a Russian line.
/// </summary>
public static class ConsoleCommandsTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL console commands: " + text);
        _passed++;
        Console.WriteLine("PASS console commands: " + text);
    }

    static string Repo => Path.GetFullPath(Path.Combine(GameDataLoader.DataFolder(), ".."));

    static readonly string[] NewCommands =
    {
        "repeat", "version", "world", "seats", "delegate", "top", "regions", "cultures", "finance", "ledger",
        "war", "relation", "truces", "neighbours", "chronicle", "perf",
        "set", "setregion", "cede", "control", "makesubject", "forcewar", "settle", "truce", "treaty", "raise"
    };

    static readonly string[] NewCheats =
        { "set", "setregion", "cede", "control", "makesubject", "forcewar", "settle", "truce", "treaty", "raise" };

    [TestSuite("--console-commands-only", Order = 2919, IncludeInDefaultRun = true,
        Description = "Console commands: inspection, cheats for any country, the network refusal, determinism, translations")]
    public static void Run()
    {
        _passed = 0;
        var language = Loc.Language;
        try
        {
            Loc.Language = "english";
            Table();
            Inspection();
            Cheats();
            Wars();
            NetworkRefusal();
            Deterministic();
            Translation();
        }
        finally { Loc.Language = language; }
        Console.WriteLine("console commands: " + _passed + " checks");
    }

    /// <summary>The 2024 world on the real map, a fresh map each time: a cession writes the map's owners.</summary>
    static Campaign World()
    {
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var why))
            throw new Exception("FAIL console commands: the world map: " + why);
        var c = Campaign.CreateBootstrap(20261207);
        c.AttachProvinceTopology(map);
        c.ConfigureSinglePlayer(Tag(c, "FRA").Id);
        return c;
    }

    static Nation Tag(Campaign c, string tag) =>
        c.NationByTag(tag) ?? throw new Exception("FAIL console commands: no " + tag + " in the bootstrap world");

    sealed class Desk
    {
        public ConsoleCommandTable Table = new();
        public ConsoleWorld World;
        public Campaign Campaign;
        public bool Network;
        public Nation Selected;
        public ScenarioState SelectedState;
        public readonly List<(float Latitude, float Longitude, float Distance)> Focus = new();
        public int PerfCalls;

        public string Run(string line) => Table.Dispatch(line, Network);
    }

    static Desk Open(Campaign c, bool network = false)
    {
        var desk = new Desk { Campaign = c, Network = network };
        desk.World = new ConsoleWorld
        {
            GetCampaign = () => desk.Campaign,
            IsNetworkGame = () => desk.Network,
            GetSelectedNation = () => desk.Selected,
            SelectNation = nation => desk.Selected = nation,
            GetSelectedState = () => desk.SelectedState,
            SelectState = state => desk.SelectedState = state,
            Focus = (latitude, longitude, distance) => desk.Focus.Add((latitude, longitude, distance)),
            EngineVersion = () => "4.8.test",
            Packages = () => new[] { "base" },
            ModFingerprint = () => "f00d",
            TakePerfSample = () =>
            {
                desk.PerfCalls++;
                var n = desk.PerfCalls;
                return new ConsolePerfSample(n * 10.0, n * 600L, desk.Campaign.ElapsedDays + n * 5, n * 4, n, 0,
                    n * 2.5, n * 50L * 1048576, 300L * 1048576, 3.2);
            }
        };
        ConsoleInspectCommands.Register(desk.World, desk.Table);
        ConsoleCheatCommands.Register(desk.World, desk.Table);
        return desk;
    }

    // ------------------------------------------------------------------ the table

    static void Table()
    {
        var desk = Open(null);
        foreach (var name in NewCommands)
        {
            var command = desk.Table.Find(name);
            Check(command is not null && command.Help.Length > 20 && command.Usage.StartsWith(name, StringComparison.Ordinal),
                $"`{name}` is on the table with a usage line and help");
        }
        Check(NewCheats.All(name => desk.Table.Find(name).Cheat == ConsoleCheat.Always) &&
              NewCommands.Except(NewCheats).All(name => desk.Table.Find(name).Cheat == ConsoleCheat.None),
            "the ten cheats are marked cheats and the sixteen readers are not");
        Check(desk.Table.Help("settle").Contains("Cheat: it changes the world directly") && !desk.Table.Help("war").Contains("Cheat"),
            "`help NAME` says when a command is a cheat");
        var listing = desk.Table.Help("");
        Check(listing.Contains("settle*") && (listing.Contains("war ·") || listing.Contains("· war")),
            "`help` marks the cheats with a star");
        Check(desk.Table.Help("war").Contains("also: warinfo"), "`help` names the aliases");
        Check(desk.Run("warinfo") == desk.Run("war"), "an alias runs the command");
        Check(desk.Run("relaton FRA").Contains("Did you mean") && desk.Run("relaton FRA").Contains("relation"),
            "a misspelt command is answered with the near ones");
        Check(desk.Run("war") == ConsoleText.L("No campaign."), "with no campaign a reader says so instead of throwing");
        Check(desk.Run("set FRA stability 50") == ConsoleText.L("No campaign."), "and so does a cheat");

        // Every command once with nothing after it, the console's own selftest: none may throw.
        var c = World();
        var bare = Open(c);
        var threw = new List<string>();
        foreach (var command in bare.Table.Commands)
            try { bare.Table.Run(command, "", false); }
            catch (Exception failure) { threw.Add(command.Name + ": " + failure.Message); }
        Check(threw.Count == 0, "every new command run bare answers without throwing (" + string.Join("; ", threw) + ")");

        Check(ConsoleCommandTable.CompleteArgument(c, "DE").Contains("DEU"), "Tab completes a country's tag");
        var region = c.States.First(state => state.NationMapIndex > 0 && !state.Name.Contains(' ') && state.Name.Length > 4);
        Check(ConsoleCommandTable.CompleteArgument(c, region.Name[..4]).Contains(region.Name),
            $"Tab completes a region's name ({region.Name})");
        Check(ConsoleCommandTable.SharedPrefix(new[] { "DEU", "DEN", "Denmark" }) == "DE", "and offers the shared beginning");
        Check(bare.Table.CompleteName("trea").SequenceEqual(new[] { "treaty" }), "Tab completes a command's name");

        // The older commands that write to the world directly are refused in a network game too:
        // every name on that list is a command the console registers.
        var sources = string.Concat(Directory.GetFiles(Path.Combine(Repo, "Scripts", "ui", "Console"), "*.cs")
            .Select(File.ReadAllText));
        var missing = ConsoleCommandTable.DirectWriters.Concat(ConsoleCommandTable.DirectWritersWithArgument)
            .Where(name => !sources.Contains($"add(\"{name}\"")).ToArray();
        Check(missing.Length == 0 && ConsoleCommandTable.DirectWriters.Contains("money") &&
              ConsoleCommandTable.DirectWriters.Contains("skip") && ConsoleCommandTable.DirectWritersWithArgument.Contains("budget"),
            "the older direct writers (money, skip, budget …) are named for the network refusal, and each is a real command" +
            (missing.Length == 0 ? "" : " - missing: " + string.Join(", ", missing)));
        var developer = File.ReadAllText(Path.Combine(Repo, "Scripts", "ui", "Console", "DeveloperConsole.cs"));
        Check(developer.Contains("table.MarkCheat(ConsoleCheat.Always, ConsoleCommandTable.DirectWriters)") &&
              developer.Contains("_table.Run(entry, argument, _context.GetNetworkConnected())") &&
              developer.Contains("RunWrite = ConsoleWorldCommands.RunCampaignWrite"),
            "the window marks them, runs every line through the guard, and writes through the simulation's write runner");
    }

    // ------------------------------------------------------------------ inspection

    static void Inspection()
    {
        var c = World();
        var desk = Open(c);
        var fra = Tag(c, "FRA");
        var deu = Tag(c, "DEU");
        var landed = c.Nations.Where(nation => c.StatesOf(nation).Length > 0).ToArray();

        var summary = desk.Run("world");
        Check(summary.Contains(c.Seed.ToString()) && summary.Contains($"of {c.Nations.Count} countries hold ground") && summary.Contains("FRA"),
            "`world` gives the seed, the countries that hold ground and who is played");

        var richest = landed.OrderByDescending(nation => nation.Gdp).ThenBy(nation => nation.Id).First();
        var top = desk.Run("top gdp 5").Split('\n');
        Check(top.Length == 6 && top[1].Contains($"1. {richest.Tag}"), $"`top gdp 5` ranks five, {richest.Tag} first");
        var largest = landed.OrderByDescending(nation => nation.Population).ThenBy(nation => nation.Id).First();
        Check(desk.Run("top pop 3").Split('\n')[1].Contains($"1. {largest.Tag}"), $"`top pop` ranks by people, {largest.Tag} first");
        Check(desk.Run("top land").Split('\n').Length == 11 && desk.Run("top land").Contains("province(s)"), "`top land` counts provinces, ten by default");
        Check(desk.Run("top nonsense").Contains("Rank by one of"), "`top` names what it can rank by");

        var regions = desk.Run("regions FRA");
        var mostPeopled = c.StatesOf(fra).OrderByDescending(state => state.Population).First();
        Check(regions.Split('\n')[1].Contains(mostPeopled.DisplayName) && regions.Contains($"{c.StatesOf(fra).Length} region(s)"),
            $"`regions FRA` counts France's regions and lists {mostPeopled.DisplayName} first");
        Check(desk.Run("regions XYZZY").Contains("No country called 'XYZZY'"), "an unknown country is named in the answer");
        var cultures = desk.Run("cultures FRA");
        Check(cultures.StartsWith("FRA:") && cultures.Contains("%"), "`cultures FRA` sums France's peoples with their shares");
        Check(desk.Run("finance DEU").Contains("public debt") && desk.Run("finance DEU").Contains("(DEU)"), "`finance DEU` shows the books");

        Check(desk.Run("ledger FRA").Contains("a week has to close first"), "`ledger` before any closed week says so");
        MoneyLedger.Book(fra, MoneyFlow.ForeignAid, 2f);
        MoneyLedger.Close(c, fra);
        Check(desk.Run("ledger FRA").Contains("ForeignAid"), "`ledger` lists a line booked in the last closed week");

        var neighbours = desk.Run("neighbours FRA");
        Check(neighbours.Contains("DEU") && neighbours.Contains("ESP"), "`neighbours FRA` names Germany and Spain");
        var relation = desk.Run("relation FRA DEU");
        Check(relation.StartsWith("FRA and DEU:") && relation.Contains("They share a land border.") && relation.Contains("treaties:"),
            "`relation FRA DEU` gives stance, treaties and the border");
        Check(desk.Run("relation DEU").StartsWith("DEU and FRA:"), "with one country named it is set against yours");
        Check(desk.Run("relation FRA FRA").Contains("no relation with itself"), "and a country is not compared with itself");

        var version = desk.Run("version");
        Check(version.Contains(GameBuildInfo.Version) && version.Contains("4.8.test") && version.Contains(c.Seed.ToString()) &&
              version.Contains("f00d"), "`version` gives the build, the engine, the content and the seed");
        var seats = desk.Run("seats");
        Check(seats.Contains("FRA") && seats.Contains("the active one") && seats.Contains("This is not a network game."),
            "`seats` names the active seat and the kind of game");

        var found = desk.Run("find German");
        Check(found.Contains("COUNTRIES") && found.Contains("DEU"), "`find` finds a country by part of its name");
        var city = CityCatalog.All.First(candidate => candidate.Name.Length > 3);
        Check(desk.Run("find " + city.Name).Contains("CITIES"), $"`find` finds a city ({city.Name})");
        Check(desk.Run("find " + mostPeopled.Name).Contains("REGIONS"), "`find` finds a region");

        Check(desk.Run("goto DEU").Contains("Germany") && desk.Selected == deu &&
              desk.Focus[^1].Latitude == deu.CapitalLatitude && desk.Focus[^1].Longitude == deu.CapitalLongitude,
            "`goto DEU` selects Germany and flies to its capital");
        var province = Enumerable.Range(1, c.ProvinceMap.ProvinceCount)
            .First(id => c.ProvinceMap.ProvinceToNation[id] == fra.MapIndex && !c.ProvinceMap.IsWater(id));
        desk.Run("goto #" + province);
        Check(desk.SelectedState?.MapIndex == c.ProvinceMap.ProvinceToState[province] &&
              Math.Abs(desk.Focus[^1].Latitude - Math.Clamp(c.ProvinceMap.CenterOf(province).Latitude, -89f, 89f)) < 1e-4f,
            "`goto #N` selects the province's region and flies to it");
        desk.Run("goto " + mostPeopled.Name);
        Check(desk.SelectedState == mostPeopled && desk.Selected == fra, "`goto REGION` selects the region and its owner");
        desk.Run("goto " + city.Name);
        Check(desk.Focus[^1].Latitude == Math.Clamp(city.Latitude, -89f, 89f) && desk.Focus[^1].Longitude == city.Longitude,
            "`goto CITY` flies to the city");
        var before = desk.Focus.Count;
        Check(desk.Run("goto qqqxxzz").Contains("Nothing on the map") && desk.Focus.Count == before, "an unknown place moves nothing");

        Check(desk.Run("chronicle FRA").StartsWith("FRA's chronicle"), "`chronicle FRA` reads France's chronicle");
        Check(desk.Run("war").Contains("at peace"), "`war` with nothing running says so");

        var formable = desk.Run("formable DEU");
        Check(formable.Contains("formable state(s)"), "`formable DEU` counts what Germany could found");
        var eligible = FormableNations.AvailableIn(c).FirstOrDefault(definition => FormableNations.Eligible(c, deu, definition));
        if (eligible is not null)
            Check(desk.Run($"formable DEU {eligible.Id}").Contains("province(s) held"),
                $"`formable DEU {eligible.Id}` lists every requirement");

        Check(desk.Run("perf").Contains("The clock has started"), "the first `perf` starts the clock");
        var perf = desk.Run("perf");
        // Numbers are written in the machine's culture, as everywhere in the console.
        Check(perf.Contains($"Over the last {10.0:0.0} s: {60.0:0.0} fps") && perf.Contains($"5 day(s), {0.5:0.00} a second") &&
              perf.Contains($"{50.0:N1} MB allocated"),
            "the second `perf` measures the stretch between: frames, days and garbage (" + perf.Split('\n')[0] + ")");

        Check(desk.Run("repeat 3 world").StartsWith("Ran 'world' 3 time(s)"), "`repeat 3 world` runs it three times");
        Check(desk.Run("repeat 0 world").StartsWith("Usage"), "`repeat` wants a count from 1 to 100");
        Check(desk.Run("repeat 2 repeat 2 world").Contains("cannot be repeated"), "and does not repeat itself");

        desk.Run("delegate trade on");
        Check(Delegation.Holds(fra, Delegation.Trade), "`delegate trade on` hands the trade desk over, through an order");
        desk.Run("delegate trade off");
        Check(!Delegation.Holds(fra, Delegation.Trade), "`delegate trade off` takes it back");
        Check(desk.Run("delegate").Contains("budget") && desk.Run("delegate nonsense on").Contains("No portfolio"),
            "`delegate` lists the portfolios and refuses one it does not know");
    }

    // ------------------------------------------------------------------ cheats

    static void Cheats()
    {
        var c = World();
        var desk = Open(c);
        var (fra, deu, lux) = (Tag(c, "FRA"), Tag(c, "DEU"), Tag(c, "LUX"));

        desk.Run("set DEU stability 40");
        desk.Run("set DEU treasury 123");
        desk.Run("set DEU debt 50");
        desk.Run("set DEU inflation 7");
        desk.Run("set DEU manpower 5000");
        desk.Run("set DEU warsupport 0.3");
        Check(Math.Abs(deu.Stability - 0.40f) < 1e-5f && Math.Abs(deu.Treasury - 123f) < 1e-4f && Math.Abs(deu.PublicDebt - 50f) < 1e-4f &&
              Math.Abs(deu.Inflation - 0.07f) < 1e-5f && Math.Abs(deu.ManpowerReserve - 5000f) < 1e-3f && Math.Abs(deu.WarSupport - 0.3f) < 1e-5f,
            "`set DEU …` sets stability, treasury, debt, inflation, manpower and war support");
        Check(fra.Stability != 0.40f || fra.Treasury != 123f, "and touches no other country");
        Check(desk.Run("set DEU").Contains("treasury $123"), "`set DEU` alone reads the figures back");
        Check(desk.Run("set DEU bogus 1").Contains("No field 'bogus'"), "an unknown field is refused");
        Check(desk.Run("set DEU stability lots").Contains("is not a number"), "a value that is not a number is refused");
        Check(desk.Run("set XYZZY stability 1").Contains("No country called 'XYZZY'"), "an unknown country is refused");
        Check(desk.Run("set DEU liberty 50").Contains("answers to nobody"), "liberty is only for a subject");

        var region = c.StatesOf(fra).OrderByDescending(state => state.Population).First();
        desk.Run($"setregion {region.Name} radicalism 60");
        Check(Math.Abs(region.Radicalism - 0.6f) < 1e-5f && region.PopulationGroups.All(group => Math.Abs(group.Radicalism - 0.6f) < 1e-5f),
            $"`setregion {region.Name} radicalism 60` sets the region and every group in it");
        desk.Run($"setregion {region.Name} stability 0.2");
        Check(Math.Abs(region.Stability - 0.2f) < 1e-5f, "`setregion … stability 0.2` takes a share either way");

        // Ownership: every province of a French region becomes Germany's.
        var ceded = c.StatesOf(fra).Where(state => state.MapIndex != fra.CapitalStateMapIndex)
            .OrderBy(state => state.Population).First(state => ConsoleWorld.ProvincesOf(c, state).Count > 0);
        var provinces = ConsoleWorld.ProvincesOf(c, ceded);
        var answer = desk.Run($"cede {ceded.Name} DEU");
        Check(answer.Contains("now belongs to DEU") && provinces.All(id => c.ProvinceMap.ProvinceToNation[id] == deu.MapIndex),
            $"`cede {ceded.Name} DEU` moves all {provinces.Count} of its provinces to Germany");
        Check(desk.Run("cede Nowhereland DEU").Contains("No region called") && desk.Run($"cede {ceded.Name} XYZZY").Contains("has to be a country"),
            "`cede` refuses a region or a country it cannot find");

        // Control without ownership.
        var held = c.StatesOf(deu).OrderBy(state => state.Population).First(state => ConsoleWorld.ProvincesOf(c, state).Count > 0);
        var heldProvinces = ConsoleWorld.ProvincesOf(c, held);
        Check(desk.Run($"control {held.Name} FRA").Contains("FRA now holds") &&
              heldProvinces.All(id => c.ProvinceController[id] == fra.MapIndex && c.ProvinceMap.ProvinceToNation[id] == deu.MapIndex),
            $"`control {held.Name} FRA` hands France the ground and leaves Germany the title");
        var one = heldProvinces[0];
        desk.Run($"control #{one} DEU");
        Check(c.ProvinceController[one] == deu.MapIndex, "`control #N DEU` hands back one province");
        Check(desk.Run($"control #{one} DEU").Contains("already holds"), "and says so when nothing changes");

        // Subjects.
        Check(desk.Run("makesubject LUX FRA").Contains("LUX answers to FRA") && lux.IsSubject && lux.OverlordId == fra.Id,
            "`makesubject LUX FRA` makes Luxembourg answer to France");
        var moved = desk.Run("makesubject LUX DEU dominion");
        Check(lux.OverlordId == deu.Id && lux.SubjectType == "dominion" && moved.Contains("no longer answers to FRA"),
            "`makesubject LUX DEU dominion` releases it from France first");
        desk.Run("set LUX liberty 80");
        Check(Math.Abs(lux.LibertyDesire - 0.8f) < 1e-5f, "`set LUX liberty 80` sets a subject's wish to leave");
        Check(desk.Run("makesubject LUX DEU emperor").Contains("No subject kind 'emperor'"), "an unknown kind is refused with the list");

        // Treaties and truces.
        var relation = CampaignDiplomacy.Get(c, fra.Id, deu.Id);
        desk.Run("treaty FRA DEU alliance");
        Check(relation.Stance == DiplomaticStance.Allied, "`treaty FRA DEU alliance` allies them");
        desk.Run("treaty FRA DEU alliance off");
        Check(relation.Stance != DiplomaticStance.Allied, "`… alliance off` breaks it");
        desk.Run("treaty FRA DEU pact");
        desk.Run("treaty FRA DEU trade");
        Check(relation.NonAggressionPact && relation.TradeAgreement && relation.Trade is not null,
            "`treaty … pact` and `… trade` sign them, the trade agreement with its terms");
        desk.Run("treaty FRA DEU trade off");
        desk.Run("treaty FRA DEU pact off");
        Check(!relation.TradeAgreement && relation.Trade is null && !relation.NonAggressionPact, "`… trade off` and `… pact off` end them");
        desk.Run("treaty FRA DEU trade");
        desk.Run("treaty FRA LUX guarantee");
        desk.Run("treaty DEU FRA embargo");
        Check(CampaignDiplomacy.Get(c, fra.Id, lux.Id).GuaranteedBy(fra.Id) && relation.EmbargoBy(deu.Id) && !relation.EmbargoBy(fra.Id),
            "a guarantee and an embargo run from the first country to the second");
        Check(desk.Run("treaty FRA DEU marriage").Contains("No treaty 'marriage'"), "an unknown treaty is refused");

        var today = c.ElapsedDays;
        desk.Run("truce FRA DEU 100");
        Check(relation.TruceUntil == today + 100 && desk.Run("truces FRA").Contains("100 day(s) left"),
            "`truce FRA DEU 100` starts a hundred-day truce, and `truces FRA` lists it");
        desk.Run("truce FRA DEU off");
        Check(relation.TruceUntil <= today && !desk.Run("truces FRA").Contains("DEU"), "`truce … off` lifts it");

        // Armies.
        var count = c.Armies.Count(army => army.NationId == fra.Id);
        var raised = desk.Run("raise FRA 3");
        var newest = c.Armies.Where(army => army.NationId == fra.Id).OrderByDescending(army => army.Id).Take(3).ToArray();
        Check(c.Armies.Count(army => army.NationId == fra.Id) == count + 3 && raised.Contains("FRA raised 3") &&
              newest.All(army => army.StateMapIndex == fra.CapitalStateMapIndex && army.Personnel > 0),
            "`raise FRA 3` puts three full divisions in France's capital region");
        desk.Run($"raise FRA 2 {region.Name}");
        Check(c.Armies.Where(army => army.NationId == fra.Id).OrderByDescending(army => army.Id).Take(2).All(army => army.StateMapIndex == region.MapIndex),
            $"`raise FRA 2 {region.Name}` puts them in the region named");
        Check(desk.Run("raise FRA 99").Contains("Between 1 and 50"), "`raise` stops at fifty");
        Check(desk.Run($"raise FRA 1 {held.Name}").Contains("holds no province") || held.NationMapIndex == fra.MapIndex,
            "`raise` refuses a region the country holds no province of");
        Check(c.Armies.Select(army => army.Id).Distinct().Count() == c.Armies.Count, "every raised division has its own id");
    }

    // ------------------------------------------------------------------ wars

    static readonly (string, string)[] Belligerents =
        { ("SRB", "HRV"), ("VEN", "GUY"), ("IND", "PAK"), ("ARM", "AZE"), ("EGY", "LBY"), ("THA", "KHM"), ("PER", "ECU") };

    static void Wars()
    {
        var c = World();
        var desk = Open(c);
        StrategicWar war = null;
        Nation attacker = null, defender = null;
        foreach (var (a, b) in Belligerents)
        {
            if (c.NationByTag(a) is not { } first || c.NationByTag(b) is not { } second) continue;
            if (c.StatesOf(first).Length == 0 || c.StatesOf(second).Length == 0) continue;
            var answer = desk.Run($"forcewar {a} {b}");
            if (!answer.StartsWith("War #")) continue;
            (attacker, defender) = (first, second);
            war = c.Wars.Last();
            break;
        }
        Check(war is not null && !war.Ended && war.AttackerId == attacker.Id && war.DefenderId == defender.Id,
            $"`forcewar {attacker?.Tag} {defender?.Tag}` starts a war between them");
        Check(desk.Run("forcewar XYZZY FRA").Contains("No country called 'XYZZY'") && desk.Run("forcewar FRA FRA").Contains("two different"),
            "`forcewar` refuses a country it cannot find, and a country against itself");

        var text = desk.Run($"war {attacker.Tag} {defender.Tag}");
        Check(text.StartsWith($"#{war.Id} ") && text.Contains($"attackers: {attacker.Tag}") && text.Contains($"defenders: {defender.Tag}"),
            "`war A B` shows the war between them, side by side");
        Check(desk.Run($"war #{war.Id}") == text && desk.Run($"war {attacker.Tag}") == text, "`war #ID` and `war TAG` find the same war");
        Check(desk.Run("war #9999").Contains("No running war #9999"), "an unknown war number is refused with the running ones");
        Check(desk.Run($"truce {attacker.Tag} {defender.Tag}").Contains("are at war"), "a truce is refused between two at war");
        Check(desk.Run("chronicle world").Contains("war_started"), "`chronicle world` shows the declaration");
        // A status quo needs a year of war; the console ends it now and puts the war's start back.
        var started = war.StartedDay;
        var settled = desk.Run($"settle #{war.Id} statusquo");
        var relation = CampaignDiplomacy.Get(c, attacker.Id, defender.Id);
        Check(war.Ended && war.StartedDay == started && relation.TruceUntil > c.ElapsedDays && settled.Contains("is over"),
            $"`settle #{war.Id} statusquo` ends a day-old war, keeps its start day and leaves a truce");
        Check(desk.Run($"settle #{war.Id}").Contains("No running war"), "a war that is over cannot be settled again");

        // forcewar lifts the truce the peace left; capitulate names the side that gives up.
        Check(desk.Run($"forcewar {attacker.Tag} {defender.Tag}").StartsWith("War #"), "`forcewar` lifts the truce a peace left");
        var rematch = c.Wars.Last();
        desk.Run($"settle {attacker.Tag} {defender.Tag} capitulate {attacker.Tag}");
        Check(rematch.Ended && rematch.WinnerId == defender.Id, $"`settle A B capitulate {attacker.Tag}`: the attacker gives up, the defender wins");
        Check(desk.Run("settle").StartsWith("Usage"), "`settle` alone explains itself");
    }

    // ------------------------------------------------------------------ network

    static readonly string[] CheatLines =
    {
        "set FRA stability 10", "setregion Paris radicalism 90", "cede Alsace DEU", "control Alsace DEU",
        "makesubject LUX FRA", "forcewar SRB HRV", "settle #0", "truce FRA DEU 100", "treaty FRA DEU alliance", "raise FRA 3"
    };

    static void NetworkRefusal()
    {
        var c = World();
        var desk = Open(c, network: true);
        var before = CampaignFingerprint.Of(c);
        var armies = c.Armies.Count;
        foreach (var line in CheatLines)
        {
            var answer = desk.Run(line);
            Check(answer.Contains("is a cheat") && answer.Contains("Refused"), $"a network game refuses `{line}`");
        }
        Check(desk.Run("repeat 3 set FRA stability 10").Contains("is a cheat"), "`repeat` cannot carry a cheat past the guard");
        Check(CampaignFingerprint.Of(c) == before && c.Armies.Count == armies, "and the world is exactly as it was");
        Check(desk.Run("world").Contains("countries hold ground") && desk.Run("relation FRA DEU").StartsWith("FRA and DEU"),
            "the readers still answer in a network game");
        Check(desk.Run("seats").Contains("This is a network game"), "`seats` says it is one");
        Check(desk.Run("delegate trade on").Contains("handed to the civil service") && Delegation.Holds(Tag(c, "FRA"), Delegation.Trade),
            "`delegate` is an ordinary order, so a network game carries it");

        var table = new ConsoleCommandTable();
        table.Add("budget", "COUNTRY", "budget", "test", _ => "read");
        table.MarkCheat(ConsoleCheat.WithArgument, "budget");
        Check(table.Dispatch("budget", true) == "read" && table.Dispatch("budget tax 40", true).Contains("is a cheat"),
            "a command that only writes with an argument still reads in a network game");
    }

    // ------------------------------------------------------------------ determinism

    static void Deterministic()
    {
        string Play(Campaign c)
        {
            var desk = Open(c);
            var region = c.StatesOf(Tag(c, "FRA")).OrderBy(state => state.Population).First(state => ConsoleWorld.ProvincesOf(c, state).Count > 0);
            foreach (var line in new[]
                     {
                         "set DEU stability 33", $"cede {region.Name} DEU", "makesubject LUX FRA", "treaty FRA ITA alliance",
                         "truce FRA ESP 50", "raise FRA 4", "forcewar SRB HRV", "settle SRB HRV white"
                     })
                desk.Run(line);
            return CampaignFingerprint.Of(c).ToString("X16");
        }
        var first = Play(World());
        var second = Play(World());
        Check(first == second, $"the same cheats on the same world leave the same world ({first})");
    }

    // ------------------------------------------------------------------ translation

    static readonly Regex Key = new("(?<![A-Za-z0-9_])L\\(\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);
    static readonly Regex Slot = new("\\{(\\d+)[^}]*\\}", RegexOptions.Compiled);

    static Dictionary<string, string> Lines(string language)
    {
        var path = Path.Combine(Repo, "game", "localization", language, "479_console_commands.json");
        Check(File.Exists(path), $"{language}/479_console_commands.json exists");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
    }

    static readonly Regex AddCall = new(
        @"\badd\(\s*""[^""]+""\s*,\s*""[^""]+""\s*,\s*""(?:[^""\\]|\\.)*""\s*,\s*(?<help>(?:(?:""(?:[^""\\]|\\.)*""|[A-Za-z]+\.Prefix)\s*\+?\s*)+)",
        RegexOptions.Compiled);
    static readonly Regex HelpPiece = new(@"""((?:[^""\\]|\\.)*)""|(?<id>[A-Za-z]+)\.Prefix", RegexOptions.Compiled);

    /// <summary>The help text of every command the console files register through add("name", "CATEGORY", "usage", "help" ...).</summary>
    static List<string> RegisteredHelp(out int addCalls)
    {
        var files = Directory.GetFiles(Path.Combine(Repo, "Scripts", "ui", "Console"), "*.cs");
        var helps = new List<string>();
        addCalls = 0;
        foreach (var file in files)
        {
            var source = File.ReadAllText(file);
            addCalls += Regex.Matches(source, @"\badd\(""").Count;
            foreach (Match call in AddCall.Matches(source))
            {
                var text = new System.Text.StringBuilder();
                foreach (Match piece in HelpPiece.Matches(call.Groups["help"].Value))
                    text.Append(piece.Groups["id"].Success ? PrefixOf(piece.Groups["id"].Value) : Regex.Unescape(piece.Groups[1].Value));
                helps.Add(text.ToString());
            }
        }
        return helps;
    }

    static string PrefixOf(string type)
    {
        var file = Directory.GetFiles(Path.Combine(Repo, "Scripts"), type + ".cs", SearchOption.AllDirectories).First();
        return Regex.Match(File.ReadAllText(file), @"const string Prefix = ""([^""]*)""").Groups[1].Value;
    }

    static void Translation()
    {
        var english = Lines("english");
        var russian = Lines("russian");
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in new[] { "ConsoleCommandTable.cs", "ConsoleWorld.cs", "ConsoleInspectCommands.cs", "ConsoleCheatCommands.cs" })
            foreach (Match match in Key.Matches(File.ReadAllText(Path.Combine(Repo, "Scripts", "ui", "Console", file))))
                keys.Add(Regex.Unescape(match.Groups[1].Value));
        var desk = Open(null);
        foreach (var name in NewCommands.Concat(new[] { "find", "goto", "formable" }))
            keys.Add(desk.Table.Find(name).Help);
        // Every registered command's help, old and new: `help NAME` looks it up through the table, so a
        // command with no Russian row reads in English on a Russian game (107 of them did until 8 December).
        var registered = RegisteredHelp(out var addCalls);
        Check(registered.Count == addCalls && registered.Count >= 130,
            $"the scan reads every one of the {addCalls} add(...) calls in the console's command files (read {registered.Count})");
        foreach (var help in registered) keys.Add(help);

        var noEnglish = keys.Where(key => !english.ContainsKey(key)).ToArray();
        var noRussian = keys.Where(key => !russian.TryGetValue(key, out var value) || value.Trim().Length == 0).ToArray();
        Check(noEnglish.Length == 0, $"all {keys.Count} console sentences have an English line" +
                                     (noEnglish.Length == 0 ? "" : ": missing " + string.Join(" | ", noEnglish.Take(5))));
        Check(noRussian.Length == 0, $"and a Russian one" + (noRussian.Length == 0 ? "" : ": missing " + string.Join(" | ", noRussian.Take(5))));
        Check(english.Keys.All(keys.Contains) && russian.Keys.All(keys.Contains), "and neither table keeps a line nothing prints");
        Check(english.All(pair => pair.Key == pair.Value), "the English lines are the sentences themselves");

        static string Slots(string text) => string.Join(",", Slot.Matches(text).Select(match => match.Groups[1].Value).Distinct().OrderBy(slot => slot));
        var dropped = russian.Where(pair => Slots(pair.Key) != Slots(pair.Value)).Select(pair => pair.Key).ToArray();
        Check(dropped.Length == 0, "every Russian line keeps every {0} of its English one" +
                                   (dropped.Length == 0 ? "" : ": " + string.Join(" | ", dropped.Take(5))));
        Check(russian.Values.All(value => !value.Contains(" вы ") && !value.Contains("Вы ") && !value.Contains(" вас ") && !value.Contains(" ваш")),
            "the Russian lines say «ты», never «вы»");

        // One key, one translation: a sentence another file already translates must read the same here.
        var others = Directory.GetFiles(Path.Combine(Repo, "game", "localization", "russian"), "*.json")
            .Where(path => !path.EndsWith("479_console_commands.json", StringComparison.Ordinal));
        var clashes = new List<string>();
        foreach (var path in others)
        {
            Dictionary<string, JsonElement> table;
            try { table = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(path), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
            catch (JsonException) { continue; }
            foreach (var (key, value) in table)
                if (value.ValueKind == JsonValueKind.String && russian.TryGetValue(key, out var mine) && mine != value.GetString())
                    clashes.Add(Path.GetFileName(path) + ": " + key);
        }
        Check(clashes.Count == 0, "no console line is translated two ways" + (clashes.Count == 0 ? "" : ": " + string.Join(" | ", clashes.Take(5))));

        // And the console speaks it.
        Loc.Language = "russian";
        try
        {
            var help = desk.Table.Help("war");
            Check(help.Contains(russian[desk.Table.Find("war").Help]), "`help war` reads in Russian when the game does");
            var refusal = new ConsoleCommandTable();
            ConsoleCheatCommands.Register(new ConsoleWorld(), refusal);
            Check(refusal.Dispatch("set FRA stability 10", true).Contains(
                    russian["{0} is a cheat. It changes the world on this machine only, and in a network game that splits the world in two. Refused."].Replace("{0}", "set")),
                "and so does the network refusal");
        }
        finally { Loc.Language = "english"; }
    }
}
