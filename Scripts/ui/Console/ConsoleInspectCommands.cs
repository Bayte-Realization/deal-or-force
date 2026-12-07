using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using DealOrForce.Simulation;
using static DealOrForce.ConsoleText;

namespace DealOrForce;

/// <summary>
/// Console commands that read the world and change nothing in it - safe in any game, a network
/// one included - and the few that act through ordinary orders (`delegate`) or only on the view
/// (`goto`). Nothing here needs the engine: the test stand runs them on a bootstrap world.
/// </summary>
internal static class ConsoleInspectCommands
{
    public static void Register(ConsoleWorld world, ConsoleCommandTable table)
    {
        RegisterConsoleCommand add = table.Add;

        // CONSOLE
        add("repeat", "CONSOLE", "repeat N COMMAND",
            "Run a command N times, at most 100, and print what the last run answered.",
            a => Repeat(world, table, a), "times");
        add("version", "CONSOLE", "version",
            "The build, the engine, the runtime, the content loaded and the campaign's seed: the line to paste into a bug report.",
            _ => Version(world), "buildinfo", "seed");

        // PLAY
        add("world", "PLAY", "world",
            "The whole world on one screen: date, seed, countries, people, output, wars, armies, who plays whom.",
            _ => WorldSummary(world), "summary");
        add("seats", "PLAY", "seats",
            "Who plays which country, which seat is active, and whether this is a network game or observer mode.",
            _ => Seats(world), "players");
        add("delegate", "PLAY", "delegate [PORTFOLIO|all] [on|off]",
            "Hand a portfolio of your government to the civil service, or take it back. Bare, it lists them all. It is an ordinary order, so a network game carries it.",
            a => Delegate(world, a), "autopilot");
        add("find", "PLAY", "find TEXT",
            "Countries, regions and cities whose name or code matches, with their tags and owners.",
            a => Find(world, a), "search", "whereis");

        // COUNTRY
        add("top", "COUNTRY", "top [gdp|population|army|land|treasury|debt|stability|warsupport|manpower|inflation] [N]",
            "The world's countries ranked by one figure, largest first. Only countries that hold ground are counted.",
            a => Top(world, a), "rank");
        add("regions", "COUNTRY", "regions [TAG]",
            "Every region a country owns, most people first, with who holds it and how restless it is.",
            a => Regions(world, a), "states");
        add("cultures", "PEOPLE", "cultures [TAG]",
            "The peoples living in a country, summed over all its regions.",
            a => Cultures(world, a), "peoples");

        // MONEY
        add("finance", "MONEY", "finance [TAG]",
            "A country's books: treasury, public debt and its share of output, arrears, credit, interest and printing.",
            a => Finance(world, a), "credit");
        add("ledger", "MONEY", "ledger [TAG]",
            "Where a country's money came from and where it went over the last closed week, line by line.",
            a => Ledger(world, a), "moneyflow");

        // WAR
        add("war", "WAR", "war [#ID | TAG | TAG TAG]",
            "One war in full: both sides, what it is over, the score and where it comes from, losses, ground taken, and any peace offer on the table.",
            a => War(world, a), "warinfo");

        // DIPLOMACY
        add("relation", "DIPLOMACY", "relation TAG [TAG]",
            "Everything between two countries: stance, opinion and every reason for it, treaties, truce, war, subject ties and border. With one country named, it and yours.",
            a => Relation(world, a), "pair");
        add("truces", "DIPLOMACY", "truces [TAG]",
            "Every truce still running, the world's or one country's, with the days left.",
            a => Truces(world, a));
        add("neighbours", "DIPLOMACY", "neighbours [TAG]",
            "The countries a country borders by land, and how it stands with each.",
            a => Neighbours(world, a), "neighbors", "borders");

        // MAP
        add("goto", "MAP", "goto TAG | region | city | #PROVINCE",
            "Fly to a country, a region, a city or a province, and select it.",
            a => Goto(world, a), "fly");

        // CONTENT
        add("chronicle", "CONTENT", "chronicle [TAG|world] [N]",
            "The newest entries of the chronicle: a country's, or with 'world' everybody's.",
            a => Chronicle(world, a), "news");
        add("formable", "CONTENT", "formable [TAG] [ID]",
            "Every state a country could proclaim itself, how much of the land it holds, and what is still missing. With an id, every requirement of that one.",
            a => Formable(world, a), "formables");

        // DEBUG
        add("perf", "DEBUG", "perf",
            "Measure the stretch since the last perf: frames a second, milliseconds a frame, campaign days a second, collections and garbage. The first call starts the clock.",
            _ => Perf(world), "frames");
    }

    // ---------------------------------------------------------------- CONSOLE

    private static string Repeat(ConsoleWorld world, ConsoleCommandTable table, string argument)
    {
        var parts = (argument ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || !int.TryParse(parts[0], out var times) || times is < 1 or > 100)
            return L("Usage: repeat 5 event - a number from 1 to 100, then the command.");
        var name = parts[1].Split(' ', 2)[0];
        var command = table.Find(name);
        if (command is null) return L("No command '{0}'.", Escape(name)) + table.Suggest(name);
        if (command.Name is "repeat" or "selftest")
            return L("{0} cannot be repeated.", command.Name);
        var last = "";
        for (var run = 0; run < times; run++) last = table.Dispatch(parts[1], world.IsNetworkGame());
        return L("Ran '{0}' {1} time(s). The last answer:", Escape(parts[1]), times) + "\n" + last;
    }

    private static string Version(ConsoleWorld world)
    {
        var campaign = world.Campaign;
        var engine = world.EngineVersion();
        var packages = world.Packages();
        var lines = new List<string>
        {
            L("Deal or Force {0} · engine {1} · {2} · {3}", GameBuildInfo.VersionLabel,
                engine.Length == 0 ? "-" : engine, RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription),
            L("Content: {0} package(s) {1} · fingerprint {2}", packages.Count,
                packages.Count == 0 ? "" : "(" + string.Join(", ", packages.Take(8)) + (packages.Count > 8 ? ", …" : "") + ")",
                world.ModFingerprint() is { Length: > 0 } print ? print : "-"),
            L("Language: {0}", Loc.Language)
        };
        if (campaign is not null)
            lines.Add(L("Campaign: scenario {0}, map {1}, seed {2}, day {3}.", campaign.ScenarioId, campaign.MapId,
                campaign.Seed, campaign.ElapsedDays.ToString("N0")));
        return Escape(string.Join("\n", lines));
    }

    // ---------------------------------------------------------------- PLAY

    private static string WorldSummary(ConsoleWorld world) => world.Read(campaign =>
    {
        var landed = campaign.Nations.Where(nation => campaign.StatesOf(nation).Length > 0).ToArray();
        var people = landed.Sum(nation => nation.Population);
        var output = landed.Sum(nation => (double)nation.Gdp);
        var played = campaign.ObserverMode || campaign.HumanSeats.Count == 0
            ? L("nobody: the computer runs every country")
            : string.Join(", ", campaign.HumanSeats.Select(id => campaign.NationById(id)?.Tag ?? "?"));
        return Escape(string.Join("\n",
            L("{0} · day {1} · seed {2} · scenario {3} · map {4}", campaign.Date.Display(campaign.Calendar, true),
                campaign.ElapsedDays.ToString("N0"), campaign.Seed, campaign.ScenarioId, campaign.MapId),
            "  " + L("{0} of {1} countries hold ground · {2} people · output {3} a year", landed.Length,
                campaign.Nations.Count, Fmt.People(people), Fmt.Money((float)output)),
            "  " + L("{0} war(s) · {1} battle(s) · {2} division(s) · {3} fleet(s) · {4} region(s) · {5} province(s)",
                campaign.Wars.Count(war => !war.Ended), campaign.Battles.Count(battle => !battle.Ended),
                campaign.Armies.Count.ToString("N0"), campaign.Fleets.Count, campaign.States.Count(state => state.NationMapIndex > 0),
                (campaign.ProvinceMap?.ProvinceCount ?? 0).ToString("N0")),
            "  " + L("Played: {0}. The clock is {1}.", played, campaign.IsPaused ? L("stopped") : L("running"))));
    });

    private static string Seats(ConsoleWorld world) => world.Read(campaign =>
    {
        var lines = new List<string>();
        for (var index = 0; index < campaign.HumanSeats.Count; index++)
        {
            var nation = campaign.NationById(campaign.HumanSeats[index]);
            var active = nation is not null && nation == campaign.Player;
            var tag = nation?.Tag ?? "?";
            var name = Escape(nation?.Name ?? "");
            lines.Add("  " + (active
                ? L("seat {0}: {1} {2} - the active one", index + 1, tag, name)
                : L("seat {0}: {1} {2}", index + 1, tag, name)));
        }
        if (lines.Count == 0) lines.Add("  " + L("No seats: nobody is played."));
        lines.Add(campaign.ObserverMode ? L("Observer mode is on: the computer runs every country.") : L("Observer mode is off."));
        lines.Add(world.IsNetworkGame()
            ? L("This is a network game: cheats are refused, orders travel to every machine.")
            : L("This is not a network game."));
        return string.Join("\n", lines);
    });

    private static string Delegate(ConsoleWorld world, string argument)
    {
        var campaign = world.Campaign;
        if (campaign is null) return L("No campaign.");
        var player = campaign.Player;
        if (player is null || campaign.ObserverMode) return L("Nobody is played. `tag TAG` picks a country first.");
        var words = Words(argument);
        if (words.Length == 0)
            return L("{0}: what the civil service runs for you.", player.Tag) + "\n" + string.Join("\n",
                Delegation.Portfolios.Select(portfolio => $"  {portfolio,-13} " +
                    (Delegation.Holds(player, portfolio) ? L("handed over") : L("in your hands"))));

        var wanted = words[0].ToLowerInvariant();
        var portfolios = wanted == "all"
            ? Delegation.Portfolios.ToArray()
            : Delegation.Portfolios.Where(portfolio => portfolio == wanted).ToArray();
        if (portfolios.Length == 0)
            return L("No portfolio called '{0}'. They are: {1}, or all.", Escape(words[0]), string.Join(", ", Delegation.Portfolios));
        bool on;
        if (words.Length < 2) on = true;
        else if (words[1].Equals("on", StringComparison.OrdinalIgnoreCase)) on = true;
        else if (words[1].Equals("off", StringComparison.OrdinalIgnoreCase)) on = false;
        else return L("Usage: delegate trade on · delegate all off");

        foreach (var portfolio in portfolios)
            campaign.Commands.Enqueue(new SetDelegationCommand { IssuerId = player.Id, Portfolio = portfolio, Delegated = on });
        campaign.Commands.ApplyAll(campaign);
        world.Refresh();
        var named = wanted == "all" ? L("every portfolio") : portfolios[0];
        return on
            ? L("{0}: handed to the civil service.", named)
            : L("{0}: back in your hands.", named);
    }

    private static string Find(ConsoleWorld world, string argument)
    {
        var text = (argument ?? "").Trim();
        if (text.Length == 0) return L("Usage: find korea");
        return world.Read(campaign =>
        {
            var lines = new List<string>();
            var countries = campaign.Nations
                .Where(nation => nation.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                 nation.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                 nation.Tag.Contains(text, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(nation => campaign.StatesOf(nation).Length > 0)
                .ThenByDescending(nation => nation.Population)
                .Take(12)
                .ToArray();
            if (countries.Length > 0)
            {
                lines.Add(L("COUNTRIES"));
                lines.AddRange(countries.Select(nation => $"  {nation.Tag}  {Escape(nation.Name)} · {Fmt.People(nation.Population)} · " +
                    (campaign.StatesOf(nation).Length > 0 ? $"{nation.Ideology} {nation.Government}" : L("holds no ground"))));
            }
            var regions = campaign.States
                .Where(state => state.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                state.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                                state.Iso.Equals(text, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(state => state.Population)
                .Take(12)
                .ToArray();
            if (regions.Length > 0)
            {
                lines.Add(L("REGIONS"));
                lines.AddRange(regions.Select(state =>
                    $"  {Escape(state.DisplayName)} ({state.Iso}) · {campaign.NationByMapIndex(state.NationMapIndex)?.Tag ?? L("unowned")} · {Fmt.People(state.Population)}"));
            }
            var cities = CityCatalog.All
                .Where(city => city.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                               city.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase))
                .Take(8)
                .ToArray();
            if (cities.Length > 0)
            {
                lines.Add(L("CITIES"));
                lines.AddRange(cities.Select(city => $"  {Escape(city.DisplayName)} · {city.Latitude:0.0}, {city.Longitude:0.0}"));
            }
            return lines.Count == 0
                ? L("Nothing on the map is called '{0}'.", Escape(text))
                : string.Join("\n", lines) + "\n" + Bb("text.muted") + L("`goto NAME` flies there.") + "[/color]";
        });
    }

    // ---------------------------------------------------------------- COUNTRY

    private static readonly string[] TopMetrics =
        { "gdp", "population", "army", "land", "treasury", "debt", "stability", "warsupport", "manpower", "inflation" };

    private static string Top(ConsoleWorld world, string argument)
    {
        var words = Words(argument);
        var metric = "gdp";
        var count = 10;
        foreach (var word in words)
        {
            if (int.TryParse(word, out var parsed)) count = Math.Clamp(parsed, 1, 50);
            else if (TopMetrics.FirstOrDefault(name => name.StartsWith(word, StringComparison.OrdinalIgnoreCase)) is { } found) metric = found;
            else if (word.Equals("pop", StringComparison.OrdinalIgnoreCase)) metric = "population";
            else return L("Rank by one of: {0}.", string.Join(", ", TopMetrics));
        }

        return world.Read(campaign =>
        {
            var men = new Dictionary<int, double>();
            foreach (var army in campaign.Armies) men[army.NationId] = men.GetValueOrDefault(army.NationId) + army.Personnel;
            var land = new Dictionary<int, int>();
            var map = campaign.ProvinceMap;
            if (map is not null)
                for (var province = 1; province <= map.ProvinceCount; province++)
                    if (!map.IsWater(province)) land[map.ProvinceToNation[province]] = land.GetValueOrDefault(map.ProvinceToNation[province]) + 1;

            Func<Nation, double> value = metric switch
            {
                "population" => nation => nation.Population,
                "army" => nation => men.GetValueOrDefault(nation.Id),
                "land" => nation => land.GetValueOrDefault(nation.MapIndex),
                "treasury" => nation => nation.Treasury,
                "debt" => nation => nation.PublicDebt,
                "stability" => nation => nation.Stability,
                "warsupport" => nation => nation.WarSupport,
                "manpower" => nation => nation.ManpowerReserve,
                "inflation" => nation => nation.Inflation,
                _ => nation => nation.Gdp
            };
            Func<double, string> show = metric switch
            {
                "population" or "army" or "manpower" => number => Fmt.People(number),
                "land" => number => L("{0} province(s)", number.ToString("N0")),
                "stability" or "warsupport" or "inflation" => number => number.ToString("P1"),
                _ => number => Fmt.Money((float)number)
            };
            var ranked = campaign.Nations
                .Where(nation => campaign.StatesOf(nation).Length > 0)
                .OrderByDescending(value)
                .ThenBy(nation => nation.Id)
                .Take(count)
                .Select((nation, index) => $"  {index + 1,3}. {nation.Tag,-5} {Escape(nation.Name),-28} {show(value(nation))}");
            return L("The first {0} by {1}:", count, metric) + "\n" + string.Join("\n", ranked);
        });
    }

    private static string Regions(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        var nation = world.Nation(argument);
        if (nation is null) return NoCountry(argument);
        var states = campaign.StatesOf(nation).OrderByDescending(state => state.Population).ToArray();
        if (states.Length == 0) return L("{0} owns no region.", nation.Tag);

        // Provinces held by somebody else, region by region: occupation is per province.
        var held = new Dictionary<int, (int Held, int Total, int Holder)>();
        var map = campaign.ProvinceMap;
        if (map is not null && campaign.ProvinceController is not null)
            for (var province = 1; province <= map.ProvinceCount; province++)
            {
                if (map.ProvinceToNation[province] != nation.MapIndex || map.IsWater(province)) continue;
                var state = map.ProvinceToState[province];
                var row = held.GetValueOrDefault(state);
                var holder = campaign.ProvinceController[province];
                row.Total++;
                if (holder != nation.MapIndex) { row.Held++; row.Holder = holder; }
                held[state] = row;
            }

        var lines = new List<string>
        {
            L("{0} ({1}): {2} region(s), {3} people, {4} province(s) held by somebody else.", Escape(nation.Name), nation.Tag,
                states.Length, Fmt.People(states.Sum(state => state.Population)), held.Values.Sum(row => row.Held))
        };
        foreach (var state in states.Take(30))
        {
            var row = held.GetValueOrDefault(state.MapIndex);
            var occupied = row.Held == 0
                ? ""
                : " · " + L("{0} of {1} province(s) held by {2}", row.Held, row.Total, campaign.NationByMapIndex(row.Holder)?.Tag ?? "?");
            lines.Add($"  {Escape(state.DisplayName),-26} {Fmt.People(state.Population),9} · " +
                      L("radicalism {0} · stability {1}", state.Radicalism.ToString("P0"), state.Stability.ToString("P0")) + occupied);
        }
        if (states.Length > 30) lines.Add("  " + L("…and {0} more.", states.Length - 30));
        return string.Join("\n", lines);
    });

    private static string Cultures(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        var nation = world.Nation(argument);
        if (nation is null) return NoCountry(argument);
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var state in campaign.StatesOf(nation))
            foreach (var (culture, size) in EconomySystem.Cultures(state))
                sizes[culture] = sizes.GetValueOrDefault(culture) + size;
        var total = Math.Max(1L, sizes.Values.Sum());
        if (sizes.Count == 0) return L("Nobody lives in {0}.", nation.Tag);
        var rows = sizes.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(14)
            .Select(pair => $"  {pair.Value / (double)total,7:P1}  {Escape(DemographyCatalog.CultureName(pair.Key))} · {Fmt.People(pair.Value)}");
        return L("{0}: {1} people of {2} culture(s).", nation.Tag, Fmt.People(total), sizes.Count) + "\n" + string.Join("\n", rows);
    });

    // ---------------------------------------------------------------- MONEY

    private static string Finance(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        var nation = world.Nation(argument);
        if (nation is null) return NoCountry(argument);
        var debtShare = nation.Gdp > 0f ? nation.PublicDebt / nation.Gdp : 0f;
        return Escape(string.Join("\n",
            L("{0} ({1}) · treasury {2} · weekly balance {3}", nation.Name, nation.Tag, Fmt.Money(nation.Treasury),
                Fmt.MoneyDelta(nation.WeeklyBalance)),
            "  " + L("public debt {0}, {1} of a year's output · arrears {2} · unpaid bills {3}", Fmt.Money(nation.PublicDebt),
                debtShare.ToString("P0"), Fmt.Money(nation.DebtArrears), Fmt.Money(nation.PaymentArrears)),
            "  " + L("credit confidence {0} · spread {1} a year · interest {2} a week · {3}", nation.CreditConfidence.ToString("P0"),
                nation.DebtSpreadAnnual.ToString("P2"), Fmt.Money(nation.DebtInterestWeekly), nation.DebtCondition),
            "  " + L("inflation {0} · printing {1} of output a year · {2}", nation.Inflation.ToString("P1"),
                nation.MoneyPrinting.ToString("P1"),
                nation.GovernmentSetsKeyRate ? L("the government sets the key rate") : L("the central bank is independent"))));
    });

    private static string Ledger(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        var nation = world.Nation(argument);
        if (nation is null) return NoCountry(argument);
        // The budget's own lines (taxes, the army, welfare…), then the ledger's flows (debt, aid, tribute…).
        var budget = nation.LedgerBudgetLastWeek;
        var budgetRows = budget is null
            ? Array.Empty<(string Flow, float In, float Out)>()
            : BudgetCore.All.Select((line, index) => (Flow: line.Id, Value: index < budget.Length ? budget[index] : 0f))
                .Select(row => (row.Flow, In: MathF.Max(0f, row.Value), Out: MathF.Min(0f, row.Value)))
                .ToArray();
        var rows = budgetRows.Concat(Enum.GetValues<MoneyFlow>()
                .Select(flow => (Flow: flow.ToString(), In: MoneyLedger.LastIn(nation, flow), Out: MoneyLedger.LastOut(nation, flow))))
            .Where(row => MathF.Abs(row.In) > 1e-6f || MathF.Abs(row.Out) > 1e-6f)
            .OrderByDescending(row => MathF.Abs(row.In) + MathF.Abs(row.Out))
            .ToArray();
        if (rows.Length == 0)
            return L("Nothing is booked for {0} yet: a week has to close first.", nation.Tag);
        var lines = rows.Select(row =>
            $"  {row.Flow,-24} {Fmt.MoneyDelta(row.In),10} {Fmt.MoneyDelta(row.Out),10}");
        return L("{0}: the last closed week, in and out by line.", nation.Tag) + "\n" + Escape(string.Join("\n", lines)) + "\n  " +
               L("In {0}, out {1}.", Fmt.Money(rows.Sum(row => row.In)), Fmt.Money(-rows.Sum(row => row.Out)));
    });

    // ---------------------------------------------------------------- WAR

    /// <summary>
    /// The war a command is about: by number (#3), between two countries, a country's own, or
    /// with nothing named the selected country's or yours. <paramref name="problem"/> says why
    /// none was found.
    /// </summary>
    internal static StrategicWar FindWar(ConsoleWorld world, Campaign campaign, string[] words, bool runningOnly, out string problem)
    {
        problem = "";
        var running = campaign.Wars.Where(war => !war.Ended).ToArray();
        if (words.Length >= 1 && int.TryParse(words[0].TrimStart('#'), out var id))
        {
            var byId = campaign.Wars.FirstOrDefault(war => war.Id == id && (!runningOnly || !war.Ended));
            if (byId is null) problem = L("No running war #{0}. {1}", id, RunningWars(campaign, running));
            return byId;
        }
        if (words.Length >= 2)
        {
            var first = ConsoleWorld.NationNamed(campaign, words[0]);
            var second = ConsoleWorld.NationNamed(campaign, words[1]);
            if (first is null || second is null) { problem = NoCountry(first is null ? words[0] : words[1]); return null; }
            var between = CampaignDiplomacy.WarBetween(campaign, first.Id, second.Id);
            if (between is null) problem = L("{0} and {1} are not at war with each other.", first.Tag, second.Tag);
            return between;
        }
        var nation = words.Length == 1 ? ConsoleWorld.NationNamed(campaign, words[0]) : world.Nation("");
        if (nation is null) { problem = words.Length == 1 ? NoCountry(words[0]) : L("No campaign."); return null; }
        var own = running.Where(war => war.Involves(nation.Id))
            .OrderByDescending(war => war.AttackerId == nation.Id || war.DefenderId == nation.Id)
            .ThenBy(war => war.Id)
            .FirstOrDefault();
        if (own is null) problem = L("{0} is at peace. {1}", nation.Tag, RunningWars(campaign, running));
        return own;
    }

    private static string RunningWars(Campaign campaign, StrategicWar[] running) => running.Length == 0
        ? L("The world is at peace.")
        : L("Running: {0}.", Escape(string.Join("; ", running.Take(8).Select(war => $"#{war.Id} {war.Name}"))));

    private static string War(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        var war = FindWar(world, campaign, Words(argument), runningOnly: false, out var problem);
        if (war is null) return problem;

        string Side(bool attacking) => string.Join(", ", war.Side(attacking).Select(id => campaign.NationById(id)?.Tag ?? "?"));
        var goal = campaign.StateByMapIndex(war.ClaimedStateMapIndex);
        var traits = new List<string>();
        if (war.Limited) traits.Add(L("limited"));
        if (war.CivilConflict) traits.Add(L("civil"));
        var lines = new List<string>
        {
            $"#{war.Id} {war.Name} · " + (war.Ended
                ? L("ended on day {0} after {1} day(s)", war.EndedDay.ToString("N0"), (war.EndedDay - war.StartedDay).ToString("N0"))
                : L("day {0} of it, since day {1}", (campaign.ElapsedDays - war.StartedDay).ToString("N0"), war.StartedDay.ToString("N0"))) +
            (traits.Count == 0 ? "" : " · " + string.Join(", ", traits)),
            "  " + L("attackers: {0}", Side(true)),
            "  " + L("defenders: {0}", Side(false)),
            "  " + L("over: {0} · war goal {1}", war.Justification.Length == 0 ? "-" : war.Justification,
                goal?.DisplayName ?? L("none")),
            "  " + L("score {0} for the attackers: battles {1}, occupation {2}, objectives {3}, support {4}",
                war.WarScore.ToString("+0.0;-0.0;0.0"), war.BattleScore.ToString("0.0"), war.OccupationScore.ToString("0.0"),
                war.ObjectiveScore.ToString("0.0"), war.SupportScore.ToString("0.0")),
            "  " + L("losses: attackers {0} ({1} killed), defenders {2} ({3} killed)", war.AttackerLosses.ToString("N0"),
                war.AttackerKilled.ToString("N0"), war.DefenderLosses.ToString("N0"), war.DefenderKilled.ToString("N0")),
            "  " + L("ground: {0} province(s) changed hands · front provinces {1}/{2}", war.OriginalController.Count.ToString("N0"),
                war.AttackerFront.Count.ToString("N0"), war.DefenderFront.Count.ToString("N0"))
        };
        if (war.PendingOfferFromId >= 0 && war.PendingOfferExpiresDay >= campaign.ElapsedDays && !war.Ended)
            lines.Add("  " + L("on the table: {0} offers {1}, until day {2}", campaign.NationById(war.PendingOfferFromId)?.Tag ?? "?",
                war.PendingOfferTerms, war.PendingOfferExpiresDay.ToString("N0")));
        if (war.LastNegotiation.Length > 0)
            lines.Add("  " + L("last negotiation: {0}", war.LastNegotiation));
        if (war.Ended && war.PeaceSummary.Length > 0)
            lines.Add("  " + L("peace: {0}", war.PeaceSummary));
        return Escape(string.Join("\n", lines));
    });

    // ---------------------------------------------------------------- DIPLOMACY

    private static string Relation(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        var words = Words(argument);
        if (words.Length == 0) return L("Usage: relation FRA [DEU] - with one country, it and yours.");
        var first = ConsoleWorld.NationNamed(campaign, words[0]);
        if (first is null) return NoCountry(words[0]);
        var second = words.Length > 1 ? ConsoleWorld.NationNamed(campaign, words[1]) : campaign.Player;
        if (second is null) return words.Length > 1 ? NoCountry(words[1]) : L("Name the second country: relation FRA DEU.");
        if (first.Id == second.Id) return L("A country has no relation with itself.");

        var relation = CampaignDiplomacy.ReadOrNeutral(campaign, first.Id, second.Id);
        var lines = new List<string>
        {
            L("{0} and {1}: {2} · opinion {3}", first.Tag, second.Tag, relation.Stance, relation.Opinion.ToString("+0.0;-0.0;0.0"))
        };
        var reasons = relation.Reasons
            .Select(reason => (Reason: reason, Weight: OpinionSystem.Weight(campaign, reason)))
            .OrderByDescending(row => MathF.Abs(row.Weight))
            .Take(10)
            .Select(row => $"{row.Reason.Id} {row.Weight:+0.0;-0.0;0.0}" +
                           (row.Reason.ExpiresDay > 0 ? " " + L("(until day {0})", row.Reason.ExpiresDay.ToString("N0")) : ""))
            .ToArray();
        lines.Add("  " + L("why: {0}", reasons.Length == 0 ? L("nothing in particular") : string.Join(", ", reasons)));

        var treaties = new List<string>();
        if (relation.Stance == DiplomaticStance.Allied)
            treaties.Add(relation.AllianceSinceDay > -9000 ? L("alliance since day {0}", relation.AllianceSinceDay.ToString("N0")) : L("alliance"));
        if (relation.NonAggressionPact) treaties.Add(L("non-aggression pact"));
        if (relation.TradeAgreement) treaties.Add(L("trade agreement"));
        if (relation.GuaranteedBy(first.Id)) treaties.Add(L("{0} guarantees {1}", first.Tag, second.Tag));
        if (relation.GuaranteedBy(second.Id)) treaties.Add(L("{0} guarantees {1}", second.Tag, first.Tag));
        if (relation.EmbargoBy(first.Id)) treaties.Add(L("{0} embargoes {1}", first.Tag, second.Tag));
        if (relation.EmbargoBy(second.Id)) treaties.Add(L("{0} embargoes {1}", second.Tag, first.Tag));
        lines.Add("  " + L("treaties: {0}", treaties.Count == 0 ? L("none") : string.Join(", ", treaties)));

        var war = CampaignDiplomacy.WarBetween(campaign, first.Id, second.Id);
        if (war is not null) lines.Add("  " + L("at war: #{0} {1}", war.Id, Escape(war.Name)));
        else if (relation.TruceUntil > campaign.ElapsedDays)
            lines.Add("  " + L("truce: {0} day(s) left, until day {1}", relation.TruceUntil - campaign.ElapsedDays,
                relation.TruceUntil.ToString("N0")));

        if (first.IsSubject && first.OverlordId == second.Id)
            lines.Add("  " + L("{0} answers to {1} as a {2}", first.Tag, second.Tag, SubjectCatalog.Of(first.SubjectType)?.Name ?? first.SubjectType));
        if (second.IsSubject && second.OverlordId == first.Id)
            lines.Add("  " + L("{0} answers to {1} as a {2}", second.Tag, first.Tag, SubjectCatalog.Of(second.SubjectType)?.Name ?? second.SubjectType));
        lines.Add("  " + (CampaignDiplomacy.SharesLandBorder(campaign, first.MapIndex, second.MapIndex)
            ? L("They share a land border.")
            : L("They share no land border.")));
        if (relation.AllianceOfferedBy > 0 && campaign.NationById(relation.AllianceOfferedBy) is { } asker)
            lines.Add("  " + L("{0} has offered an alliance, on day {1}.", asker.Tag, relation.AllianceOfferedDay.ToString("N0")));
        return string.Join("\n", lines);
    });

    private static string Truces(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        Nation nation = null;
        if ((argument ?? "").Trim().Length > 0)
        {
            nation = ConsoleWorld.NationNamed(campaign, argument);
            if (nation is null) return NoCountry(argument);
        }
        var today = campaign.ElapsedDays;
        var truces = campaign.Relations.Values.Concat(campaign.DormantRelations.Values)
            .Where(relation => relation.TruceUntil > today &&
                               (nation is null || relation.A == nation.Id || relation.B == nation.Id))
            .OrderByDescending(relation => relation.TruceUntil)
            .ThenBy(relation => relation.A)
            .ThenBy(relation => relation.B)
            .ToArray();
        if (truces.Length == 0)
            return nation is null ? L("No truce is running anywhere.") : L("{0} has no truce running.", nation.Tag);
        var lines = truces.Take(40).Select(relation =>
            $"  {campaign.NationById(relation.A)?.Tag ?? "?"} – {campaign.NationById(relation.B)?.Tag ?? "?"} · " +
            L("{0} day(s) left, until day {1}", relation.TruceUntil - today, relation.TruceUntil.ToString("N0")));
        return L("{0} truce(s) running:", truces.Length) + "\n" + string.Join("\n", lines) +
               (truces.Length > 40 ? "\n  " + L("…and {0} more.", truces.Length - 40) : "");
    });

    private static string Neighbours(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        var nation = world.Nation(argument);
        if (nation is null) return NoCountry(argument);
        var neighbours = CampaignDiplomacy.Neighbours(campaign, nation.MapIndex)
            .Select(campaign.NationByMapIndex)
            .Where(other => other is not null && other.Id != nation.Id)
            .OrderBy(other => other.Tag, StringComparer.Ordinal)
            .ToArray();
        if (neighbours.Length == 0) return L("{0} has no land neighbour.", nation.Tag);
        var lines = neighbours.Select(other =>
        {
            var relation = CampaignDiplomacy.ReadOrNeutral(campaign, nation.Id, other.Id);
            var marks = new List<string>();
            if (CampaignDiplomacy.AtWar(campaign, nation.Id, other.Id)) marks.Add(L("at war"));
            if (relation.TruceUntil > campaign.ElapsedDays) marks.Add(L("truce"));
            if (other.IsSubject && other.OverlordId == nation.Id) marks.Add(L("answers to {0}", nation.Tag));
            if (nation.IsSubject && nation.OverlordId == other.Id) marks.Add(L("{0} answers to it", nation.Tag));
            return $"  {other.Tag,-5} {Escape(other.Name),-28} {relation.Stance,-9} {relation.Opinion,7:+0.0;-0.0;0.0}" +
                   (marks.Count == 0 ? "" : "  " + string.Join(", ", marks));
        });
        return L("{0} has {1} land neighbour(s):", nation.Tag, neighbours.Length) + "\n" + string.Join("\n", lines);
    });

    // ---------------------------------------------------------------- MAP

    private static string Goto(ConsoleWorld world, string argument)
    {
        var text = (argument ?? "").Trim();
        if (text.Length == 0) return L("Usage: goto DEU · goto bavaria · goto Paris · goto #1234");
        var campaign = world.Campaign;
        if (campaign is null) return L("No campaign.");

        string answer;
        (float Latitude, float Longitude, float Distance) target;
        var lockTaken = campaign.TryEnterRead(2000);
        if (!lockTaken) return L("The world is busy finishing a step. Try again in a moment.");
        try
        {
            if (!Resolve(world, campaign, text, out answer, out target)) return answer;
        }
        finally { campaign.ExitRead(); }

        if (world.Focus is null) return answer + " " + L("(There is no map to move.)");
        world.Focus(Math.Clamp(target.Latitude, -89f, 89f), target.Longitude, target.Distance);
        world.Refresh();
        return answer;
    }

    private static bool Resolve(ConsoleWorld world, Campaign campaign, string text, out string answer,
        out (float Latitude, float Longitude, float Distance) target)
    {
        target = default;
        if (ConsoleWorld.TryProvince(campaign, text, out var province) && (text.StartsWith('#') || text.All(char.IsDigit)))
        {
            var map = campaign.ProvinceMap;
            var state = campaign.StateByMapIndex(map.ProvinceToState[province]);
            var owner = campaign.NationByMapIndex(map.ProvinceToNation[province]);
            if (state is not null) world.SelectState(state);
            if (owner is not null) world.SelectNation(owner);
            var centre = map.CenterOf(province);
            target = (centre.Latitude, centre.Longitude, 6f);
            answer = Escape(L("Province #{0} · {1} · {2}", province.ToString("N0"), state?.DisplayName ?? "-", owner?.Tag ?? L("unowned")));
            return true;
        }
        var byTag = campaign.NationByTag(text);
        if (byTag is not null) return Country(world, byTag, out answer, out target);
        var region = campaign.States.FirstOrDefault(state =>
            string.Equals(state.Name, text, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(state.DisplayName, text, StringComparison.OrdinalIgnoreCase));
        if (region is not null) return Region(world, campaign, region, out answer, out target);
        var city = CityCatalog.All.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, text, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(candidate.DisplayName, text, StringComparison.OrdinalIgnoreCase));
        if (city is not null)
        {
            target = (city.Latitude, city.Longitude, 6f);
            answer = Escape($"{city.DisplayName} · {city.Latitude:0.00}, {city.Longitude:0.00}");
            return true;
        }
        region = ConsoleWorld.RegionNamed(campaign, text);
        if (region is not null) return Region(world, campaign, region, out answer, out target);
        var nation = ConsoleWorld.NationNamed(campaign, text);
        if (nation is not null) return Country(world, nation, out answer, out target);
        city = CityCatalog.All.FirstOrDefault(candidate => candidate.Name.Contains(text, StringComparison.OrdinalIgnoreCase));
        if (city is not null)
        {
            target = (city.Latitude, city.Longitude, 6f);
            answer = Escape($"{city.DisplayName} · {city.Latitude:0.00}, {city.Longitude:0.00}");
            return true;
        }
        answer = L("Nothing on the map is called '{0}'.", Escape(text));
        return false;
    }

    private static bool Country(ConsoleWorld world, Nation nation, out string answer,
        out (float Latitude, float Longitude, float Distance) target)
    {
        world.SelectNation(nation);
        target = (nation.CapitalLatitude, nation.CapitalLongitude, 8f);
        answer = Escape(L("{0} ({1}) · capital {2}", nation.Name, nation.Tag, nation.CapitalName));
        return true;
    }

    private static bool Region(ConsoleWorld world, Campaign campaign, ScenarioState region, out string answer,
        out (float Latitude, float Longitude, float Distance) target)
    {
        var owner = campaign.NationByMapIndex(region.NationMapIndex);
        world.SelectState(region);
        if (owner is not null) world.SelectNation(owner);
        var provinces = ConsoleWorld.ProvincesOf(campaign, region);
        double latitude = 0, longitude = 0;
        foreach (var province in provinces.Take(400))
        {
            var centre = campaign.ProvinceMap.CenterOf(province);
            latitude += centre.Latitude;
            longitude += centre.Longitude;
        }
        var counted = Math.Min(400, provinces.Count);
        target = counted == 0
            ? (owner?.CapitalLatitude ?? 0f, owner?.CapitalLongitude ?? 0f, 9f)
            : ((float)(latitude / counted), (float)(longitude / counted), 9f);
        answer = Escape($"{region.DisplayName} · {owner?.Tag ?? L("unowned")} · {Fmt.People(region.Population)}");
        return true;
    }

    // ---------------------------------------------------------------- CONTENT

    private static string Chronicle(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        var words = Words(argument);
        var count = 10;
        var wholeWorld = false;
        Nation nation = null;
        foreach (var word in words)
        {
            if (int.TryParse(word, out var parsed)) count = Math.Clamp(parsed, 1, 40);
            else if (word.Equals("world", StringComparison.OrdinalIgnoreCase)) wholeWorld = true;
            else if ((nation = ConsoleWorld.NationNamed(campaign, word)) is null) return NoCountry(word);
        }
        if (wholeWorld)
        {
            var entries = campaign.Chronicle.Entries.Where(entry => entry.Public).Reverse().Take(count).ToArray();
            if (entries.Length == 0) return L("Nothing has been written yet.");
            return L("The world's chronicle, newest first:") + "\n" + Escape(string.Join("\n", entries.Select(entry =>
                $"  {entry.Date.Display(campaign.Calendar, false)} · {entry.Kind} · {entry.ActorName}" +
                (entry.TargetName.Length > 0 ? " → " + entry.TargetName : "") +
                (entry.Subject.Length > 0 ? " · " + entry.Subject : ""))));
        }
        nation ??= world.Nation("");
        if (nation is null) return L("No campaign.");
        var lines = CampaignChronicle.Read(campaign, nation).Take(count).Select(line => "  " + line.Text);
        return L("{0}'s chronicle, newest first:", nation.Tag) + "\n" + Escape(string.Join("\n", lines));
    });

    private static string Formable(ConsoleWorld world, string argument) => world.Read(campaign =>
    {
        Nation nation = null;
        FormableNation chosen = null;
        foreach (var word in Words(argument))
        {
            if (FormableNations.Find(campaign, word) is { } definition) chosen = definition;
            else if ((nation = ConsoleWorld.NationNamed(campaign, word)) is null)
                return L("'{0}' is neither a country nor a formable state.", Escape(word));
        }
        nation ??= world.Nation("");
        if (nation is null) return L("No campaign.");

        if (chosen is not null)
        {
            var status = FormableNations.Evaluate(campaign, nation, chosen);
            return L("{0} as {1} ({2}): {3} of {4} province(s) held, {5} needed, costs {6}.", nation.Tag, Escape(chosen.Name), chosen.Id,
                       status.Owned, status.Total, Math.Max(0, status.Required), Fmt.Money(status.Cost)) + "\n" +
                   string.Join("\n", status.Requirements.Select(requirement =>
                       $"  {(requirement.Met ? Bb("state.positive") + "✓" : Bb("state.negative") + "✗")}[/color] {Escape(requirement.Label)}"));
        }

        var all = FormableNations.AvailableIn(campaign).ToArray();
        var eligible = all.Where(definition => FormableNations.Eligible(campaign, nation, definition)).ToArray();
        if (eligible.Length == 0)
            return L("{0} is not a founding country of any of the {1} formable state(s).", nation.Tag, all.Length);
        var rows = eligible.Select(definition =>
        {
            var status = FormableNations.Evaluate(campaign, nation, definition);
            var missing = status.Requirements.Where(requirement => !requirement.Met).ToArray();
            var mark = status.CanForm ? Bb("state.positive") + ">" : Bb("text.muted") + " ";
            return $"  {mark} {definition.Id}[/color] · {Escape(definition.Name)} · " +
                   L("{0}/{1} province(s)", status.Owned, Math.Max(0, status.Required)) +
                   (missing.Length == 0 ? " · " + L("ready") : " · " + L("missing: {0}", Escape(string.Join("; ", missing.Take(3).Select(requirement => requirement.Label)))));
        });
        return L("{0} could found {1} of {2} formable state(s); `formable ID` lists every requirement.", nation.Tag, eligible.Length, all.Length) +
               "\n" + string.Join("\n", rows);
    });

    // ---------------------------------------------------------------- DEBUG

    private static string Perf(ConsoleWorld world)
    {
        if (world.TakePerfSample is null) return L("There are no frames to measure here.");
        var now = world.TakePerfSample();
        var last = world.LastPerf;
        world.LastPerf = now;
        if (last is not { } before || now.Seconds <= before.Seconds)
            return L("The clock has started: heap {0} MB, {1} frames drawn so far. Run perf again after a while to measure the stretch between.",
                (now.HeapBytes / 1048576.0).ToString("N1"), now.Frames.ToString("N0"));

        var seconds = Math.Max(0.001, now.Seconds - before.Seconds);
        var frames = Math.Max(0, now.Frames - before.Frames);
        var days = now.ElapsedDays - before.ElapsedDays;
        var allocated = Math.Max(0, now.AllocatedBytes - before.AllocatedBytes) / 1048576.0;
        var slowest = SimProfiler.All.OrderByDescending(sample => sample.AverageMilliseconds).Take(3)
            .Select(sample => $"{sample.Name} {sample.AverageMilliseconds:0.00} ms").ToArray();
        var lines = new List<string>
        {
            L("Over the last {0} s: {1} fps, {2} ms a frame on average; this frame's processing took {3} ms.",
                seconds.ToString("0.0"), (frames / seconds).ToString("0.0"),
                (frames == 0 ? 0 : seconds * 1000.0 / frames).ToString("0.0"), now.FrameProcessMilliseconds.ToString("0.00")),
            "  " + L("campaign: {0} day(s), {1} a second", days.ToString("N0"), (days / seconds).ToString("0.00")),
            "  " + L("collector: {0}/{1}/{2} collection(s) young/middle/old, {3} ms paused · {4} MB allocated, {5} MB a second · heap {6} MB",
                now.Gen0 - before.Gen0, now.Gen1 - before.Gen1, now.Gen2 - before.Gen2,
                (now.PauseMilliseconds - before.PauseMilliseconds).ToString("0.0"), allocated.ToString("N1"),
                (allocated / seconds).ToString("N1"), (now.HeapBytes / 1048576.0).ToString("N1"))
        };
        if (slowest.Length > 0)
            lines.Add("  " + L("slowest simulation passes: {0}; `sim` has the rest", Escape(string.Join(", ", slowest))));
        return string.Join("\n", lines);
    }

    internal static string NoCountry(string text) =>
        (text ?? "").Trim().Length == 0 ? L("No campaign.") : L("No country called '{0}'.", Escape(text.Trim()));
}
