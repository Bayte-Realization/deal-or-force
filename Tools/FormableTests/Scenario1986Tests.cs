using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// The 1986 scenario (game/scenarios/1986, studio board T8): the test version a player can start
/// from the scenario list, on the data of history/&lt;category&gt;/1986.
///
///   1. it is listed beside 2024, opens on 1 January 1986 as the Soviet Union, builds without a complaint;
///   2. its 205 countries are its roster's: the Union, Yugoslavia, Czechoslovakia and the two Germanies
///      stand, their successor states do not;
///   3. its rulers, blocs, satellites, opening wars and nuclear club are the ones its history writes;
///   4. on the map Moscow and Kyiv are the Union's, West Berlin the Federal Republic's, Aden South Yemen's;
///   5. the scenario checks pass on its first morning;
///   6. it runs a year (<c>--days N</c>) without a fault and its countries live through it;
///   7. it saves and loads as itself, and 2024 opens with its recorded fingerprint afterwards.
///
/// <c>FormableTests --scenario-1986-only [--days N] [--seeds a,b]</c>; in the default run with one seed and 365 days.
/// </summary>
public static class Scenario1986Tests
{
    public const string Id = "1986";

    /// <summary>2024 on day 0, CreateBootstrap(42): the fingerprint ScenarioPipelineTests records
    /// (moved on 8 December 2026 with the conflicts of 1 January 2024; it was 15476982517201904408, then 15578630980274374763; re-blessed for 0.11.0.0 on 14 December 2026: Value-Added/Services GDP, building scale, KOR taxes, Ganghwa Island, nuclear warheads; was 17587860662808847500 before value-added zero-guard).</summary>
    private const ulong Base2024Seed42DayZero = Scenario2024GoldenTests.UnmappedSeed42Day0;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("scenario 1986: " + label);
        Console.WriteLine("PASS scenario 1986: " + label);
    }

    [TestSuite("--scenario-1986-only", Order = 2924, IncludeInDefaultRun = true,
        Description = "The 1986 scenario: listed, its roster, rulers, blocs, wars, nuclear club and borders, day-0 checks, a year's run, save and load; 2024 unchanged.")]
    public static void Run(string[] args)
    {
        var daysAt = Array.IndexOf(args, "--days");
        var days = daysAt >= 0 && daysAt + 1 < args.Length && int.TryParse(args[daysAt + 1], out var d) ? d : 365;
        var seedsAt = Array.IndexOf(args, "--seeds");
        var seeds = seedsAt >= 0 && seedsAt + 1 < args.Length ? args[seedsAt + 1].Split(',').Select(int.Parse).ToArray() : new[] { 1986 };
        // Capture base 2024 day-0 fingerprint before loading 1986 so this test validates clean scenario isolation
        // across Track C's economy/tax/building balance updates while golden 2024 constants wait for Wave 2 re-blessing.
        var base2024Before = CampaignFingerprint.Of(Campaign.CreateBootstrap(42));
        try
        {
            foreach (var seed in seeds) One(seed, days);
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261207));
        }
        var base2024After = CampaignFingerprint.Of(Campaign.CreateBootstrap(42));
        Check(base2024After == base2024Before && base2024After == Base2024Seed42DayZero,
            $"after the 1986 world in the same process, 2024 opens with its recorded fingerprint ({base2024After})");

        // A flag kept for an old regime is not the flag of the same country in 2024 because the
        // ideology names match: Lesotho's 1966 flag, the Mali Federation's, the State of Burma's
        // and Seychelles' of 1976 flew over 2024 until 9 December 2026.
        var world2024 = Campaign.CreateBootstrap(42);
        new ModLoader().ApplyCampaignData(world2024);
        Check(FormableNations.Find("german_reunification") is null, "2024's Germany has no reunification to proclaim: the state is 1986's content");
        foreach (var tag in new[] { "LSO", "MLI", "MMR", "SYC", "CHN", "LAO" })
        {
            var flag = world2024.NationByTag(tag) is { } nation ? FlagCatalog.Resolve(world2024, nation) : "";
            Check(flag == "flag_" + tag.ToLowerInvariant(), $"2024's {tag} flies its own flag of today ({flag})");
        }
    }

    private static void One(int seed, int days)
    {
        // 1. Listed, and what it opens on.
        var listed = ScenarioLibrary.Discover(Array.Empty<string>(), "");
        Check(listed.Count >= 2 && listed[0].Id == "2024" && listed.Any(e => e.Id == Id),
            "the scenario list shows 1986 beside 2024, 2024 first: " + string.Join(", ", listed.Select(e => e.Id)));
        var entry = listed.First(e => e.Id == Id);
        Check(entry.WorldFile.Length == 0 && entry.Manifest is { IsGenerated: true, Listed: true },
            "it is a world built from history, not a world file");
        var campaign = ScenarioLibrary.Create(entry, seed);
        new ModLoader().ApplyCampaignData(campaign);
        Check(ScenarioCatalog.LastWorldErrors.Count == 0,
            $"seed {seed}: the world builds without a complaint: " + string.Join("; ", ScenarioCatalog.LastWorldErrors.Take(8)));
        Check(campaign.OwnWorld && campaign.ScenarioId == Id && campaign.HistoryFolder == Id && ScenarioHistory.Folder == Id,
            "it is a world of its own and reads history/<category>/1986");
        Check(campaign.Date.Year == 1986 && campaign.Date.Month == 1 && campaign.Date.Day == 1, $"it opens on 1 January 1986 ({campaign.Date.Display()})");
        Check(campaign.Player?.Tag == "SOV" && campaign.HumanSeats.Count == 1, "as the Soviet Union, with one human seat");
        Check(ScenarioWorld.Flag(campaign, ScenarioWorld.SeedsFactions) && Factions.All.All(f => f.Id != "ansar_allah" && f.Id != "rapid_support_forces") &&
              Factions.All.Any(f => f.Tag == "MJH"), "its factions are its own history's (the mujahideen), not 2024's (the Houthis, the RSF)");
        Check(EventCatalog.All.All(e => !e.Id.StartsWith("w6g_", StringComparison.Ordinal)), "2024's flashpoint events are left out");

        // 2. Its countries.
        var roster = RosterTags();
        Check(roster.Count == 205, $"the roster lists 205 countries ({roster.Count})");
        var missing = roster.Where(tag => campaign.NationByTag(tag) is null).ToList();
        Check(missing.Count == 0, "every country of the roster exists" + (missing.Count > 0 ? ": missing " + string.Join(", ", missing.Take(10)) : ""));
        var successors = new[]
        {
            "RUS", "UKR", "BLR", "KAZ", "UZB", "TKM", "KGZ", "TJK", "AZE", "ARM", "GEO", "MDA", "LTU", "LVA", "EST",
            "SRB", "HRV", "BIH", "SVN", "MKD", "MNE", "KOS", "CZE", "SVK", "CUW", "SXM", "MHL", "FSM", "PLW", "NAM"
        };
        var standing = successors.Where(tag => campaign.NationByTag(tag) is { } n && campaign.HasOwnedLand(n)).ToList();
        Check(standing.Count == 0, "the successor states of 1991-1993 hold no ground" + (standing.Count > 0 ? ": " + string.Join(", ", standing) : ""));
        var sov = campaign.NationByTag("SOV");
        var deu = campaign.NationByTag("DEU");
        var ddr = campaign.NationByTag("DDR");
        var yug = campaign.NationByTag("YUG");
        var csk = campaign.NationByTag("CSK");
        var ymd = campaign.NationByTag("YMD");
        Check(sov!.Name == "Soviet Union" && sov.CapitalName.Contains("Moscow", StringComparison.OrdinalIgnoreCase), $"the Union is governed from Moscow ({sov.CapitalName})");
        Check(deu!.Name == "West Germany" && deu.CapitalName.Contains("Bonn", StringComparison.OrdinalIgnoreCase), $"DEU is West Germany, governed from Bonn ({deu.CapitalName})");
        Check(ddr!.CapitalName.Contains("Berlin", StringComparison.OrdinalIgnoreCase) && yug!.CapitalName.Contains("Belgrade", StringComparison.OrdinalIgnoreCase) &&
              csk!.CapitalName.Contains("Prague", StringComparison.OrdinalIgnoreCase) && ymd!.CapitalName.Contains("Aden", StringComparison.OrdinalIgnoreCase),
            "the GDR, Yugoslavia, Czechoslovakia and South Yemen have their capitals");
        Check(new[] { "de_sn", "de_bb", "de_mv", "de_th", "de_st" }.All(id => campaign.States.First(s => s.Id == id).NationId == "DDR"),
            "the five eastern Lander are the GDR's");
        Check(campaign.States.Count(s => s.NationId == "SOV") > 150, $"the republics' regions are the Union's ({campaign.States.Count(s => s.NationId == "SOV")})");

        // 3. Its rulers, blocs, satellites, wars and nuclear club.
        var wrongRulers = AuthoredHeads().Where(p => campaign.NationByTag(p.Key) is { } n && Rulers.HeadOfState(campaign, n).Name != p.Value)
            .Select(p => $"{p.Key} {Rulers.HeadOfState(campaign, campaign.NationByTag(p.Key)).Name} (written {p.Value})").ToList();
        Check(wrongRulers.Count == 0, "every head of state is the one 1986's history writes" + (wrongRulers.Count > 0 ? ": " + string.Join(", ", wrongRulers.Take(6)) : ""));
        Check(Rulers.HeadOfState(campaign, sov).Name == "Mikhail Gorbachev" && Rulers.HeadOfState(campaign, campaign.NationByTag("USA")).Name == "Ronald Reagan" &&
              Rulers.HeadOfGovernment(campaign, campaign.NationByTag("GBR")).Name == "Margaret Thatcher" && Rulers.HeadOfState(campaign, ddr).Name == "Erich Honecker",
            "Gorbachev, Reagan, Thatcher and Honecker govern");
        var nato = campaign.Organizations.FirstOrDefault(o => !o.Dissolved && o.Name == "NATO");
        var warsaw = campaign.Organizations.FirstOrDefault(o => !o.Dissolved && o.Name.Contains("Warsaw", StringComparison.OrdinalIgnoreCase));
        Check(nato is not null && nato.Members.Contains(campaign.NationByTag("USA").Id) && nato.Members.Contains(deu.Id) && !nato.Members.Contains(ddr.Id),
            "NATO stands, with the United States and West Germany");
        Check(warsaw is not null && warsaw.Members.Contains(sov.Id) && warsaw.Members.Contains(ddr.Id) && warsaw.Members.Contains(csk.Id),
            "the Warsaw Pact stands, with the Union, the GDR and Czechoslovakia");
        Check(SubjectSystem.OverlordOf(campaign, ddr)?.Tag == "SOV", "the GDR is the Union's satellite");
        var bhutan = campaign.NationByTag("BTN");
        Check(bhutan is { IsSubject: true, SubjectSinceDay: 0 } && SubjectSystem.OverlordOf(campaign, bhutan)?.Tag == "IND",
            "the opening treaty gives India no advance credit toward annexing Bhutan");
        var open = campaign.Wars.Where(w => !w.Ended).Select(w => w.Name).ToList();
        Check(open.Contains("Iran-Iraq War") && open.Count >= 3, "the opening wars are 1986's: " + string.Join(", ", open));
        Check(!open.Any(name => name.Contains("Ukrain", StringComparison.OrdinalIgnoreCase)), "the Russo-Ukrainian war is not opened");
        Check(Deterrence.Holders.ContainsKey("SOV") && Deterrence.Holders.ContainsKey("USA") && Deterrence.Holders.ContainsKey("CHN") &&
              !Deterrence.Holders.ContainsKey("RUS") && !Deterrence.Holders.ContainsKey("PRK"),
            "the nuclear club is 1986's: the Union, not Russia, and no North Korea");

        // 4. On the map; 5. the scenario checks.
        Check(ScenarioWorldCheck.AttachMap(campaign, out var message), "the map attaches: " + message);
        var map = campaign.ProvinceMap;
        int OwnerAt(float longitude, float latitude)
        {
            var column = (int)((longitude + 180f) / 360f * map.Width);
            var row = (int)((90f - latitude) / 180f * map.Height);
            return map.ProvinceToNation[map.CellToProvince[row * map.Width + column]];
        }
        Check(OwnerAt(37.62f, 55.75f) == sov.MapIndex && OwnerAt(30.52f, 50.45f) == sov.MapIndex && OwnerAt(76.9f, 43.25f) == sov.MapIndex,
            "Moscow, Kyiv and Alma-Ata are the Union's on the ground");
        Check(OwnerAt(13.30f, 52.52f) == deu.MapIndex && OwnerAt(13.60f, 52.52f) == ddr.MapIndex,
            "West Berlin is the Federal Republic's and East Berlin the GDR's");
        // The two Berlins: West Berlin one compact enclave inside the GDR, the Federal Republic's; East Berlin the
        // GDR's capital; each a region of its own.
        const int West = 34139, East = 34140;
        double Area(int province, out int pieces)
        {
            var cells = new HashSet<int>();
            for (var cell = 0; cell < map.CellToProvince.Length; cell++) if (map.CellToProvince[cell] == province) cells.Add(cell);
            var km = 0.0;
            var left = new HashSet<int>(cells);
            foreach (var cell in cells)
                km += 6.96 * 6.96 * Math.Cos((90.0 - (cell / map.Width + 0.5) / map.Height * 180.0) * Math.PI / 180.0);
            pieces = 0;
            while (left.Count > 0)
            {
                pieces++;
                var queue = new Queue<int>();
                var first = left.First();
                left.Remove(first); queue.Enqueue(first);
                while (queue.Count > 0)
                {
                    var at = queue.Dequeue();
                    foreach (var step in new[] { -1, 1, -map.Width, map.Width, -map.Width - 1, -map.Width + 1, map.Width - 1, map.Width + 1 })
                        if (left.Remove(at + step)) queue.Enqueue(at + step);
                }
            }
            return km;
        }
        var westKm = Area(West, out var westPieces);
        var eastKm = Area(East, out _);
        Check(map.ProvinceToNation[West] == deu.MapIndex && campaign.ProvinceController[West] == deu.MapIndex && westPieces == 1 && westKm is > 380 and < 650,
            $"West Berlin is the Federal Republic's, in one piece of about 480 km2 ({westKm:0} km2, {westPieces} piece)");
        Check(map.LandNeighbors[West].Length > 0 && map.LandNeighbors[West].All(n => map.ProvinceToNation[n] == ddr.MapIndex),
            "West Berlin is an enclave: every province beside it is the GDR's");
        Check(map.ProvinceToNation[East] == ddr.MapIndex && campaign.ProvinceController[East] == ddr.MapIndex && ddr.CapitalProvinceId == East && eastKm is > 280 and < 520,
            $"East Berlin is the GDR's and its capital ({eastKm:0} km2, capital province {ddr.CapitalProvinceId})");
        var westRegion = campaign.States.FirstOrDefault(r => r.Id == "de_be_west");
        var eastRegion = campaign.States.FirstOrDefault(r => r.Id == "de_be_east");
        Check(westRegion is { NationId: "DEU", Name: "West Berlin" } && eastRegion is { NationId: "DDR", Name: "East Berlin" } &&
              map.ProvinceToState[West] == westRegion.MapIndex && map.ProvinceToState[East] == eastRegion.MapIndex && westRegion.Population > 0,
            "the two Berlins are regions of their own, by those names");
        OldSaveCarriesOver();
        ScenarioLibrary.Create(entry, seed);
        ScenarioHistory.Use(campaign);
        Check(OwnerAt(20.46f, 44.82f) == yug.MapIndex && OwnerAt(15.98f, 45.81f) == yug.MapIndex && OwnerAt(17.11f, 48.15f) == csk.MapIndex,
            "Belgrade and Zagreb are Yugoslavia's, Bratislava Czechoslovakia's");
        var report = ScenarioWorldCheck.DayZero(campaign, ScenarioWorld.Locate(campaign.ScenarioId));
        foreach (var note in report.Notes) Console.WriteLine($"INFO scenario 1986 seed {seed}: {note}");
        Check(report.Passed, "the day-0 checks pass: " + string.Join("; ", report.Failures.Take(8)));
        Check(report.Notes.Any(n => n.StartsWith("205 authored GDP", StringComparison.Ordinal)), "all 205 written economies open on their figures");

        // The GDR is whole and its own: no foreign garrison holds its ground (the Group of Soviet Forces in
        // Germany is a garrison, not an occupation), and only West Berlin inside it is the Federal Republic's.
        var gdrStates = new HashSet<int>(campaign.States.Where(s => s.Id is "de_sn" or "de_bb" or "de_mv" or "de_th" or "de_st").Select(s => s.MapIndex));
        var gdrWrong = Enumerable.Range(1, map.ProvinceCount)
            .Where(p => !map.IsWater(p) && gdrStates.Contains(map.ProvinceToState[p]) &&
                        (map.ProvinceToNation[p] != ddr.MapIndex || campaign.ProvinceController[p] != ddr.MapIndex))
            .Select(p => $"{p} owner {map.ProvinceToNation[p]} controller {campaign.ProvinceController[p]}").ToList();
        Check(gdrStates.Count == 5 && gdrWrong.Count == 0,
            "every province of the five GDR states is the GDR's, owned and controlled" + (gdrWrong.Count > 0 ? ": " + string.Join(", ", gdrWrong.Take(6)) : ""));
        Check(ddr.CapitalProvinceId > 0 && map.ProvinceToNation[ddr.CapitalProvinceId] == ddr.MapIndex &&
              campaign.ProvinceController[ddr.CapitalProvinceId] == ddr.MapIndex, "East Berlin, the GDR's capital, is its own");
        Check(campaign.LandArrangements.All(a => a.OwnerId != ddr.Id), "no arrangement hands GDR ground to anybody");

        // The insurgencies of 1986 are at war on the first morning, with their patrons' armies beside them.
        var factionTags = Factions.All.Where(f => f.Date.Length == 0).Select(f => f.Tag).ToList();
        var unborn = factionTags.Where(tag => campaign.NationByTag(tag) is not { } n || !campaign.HasOwnedLand(n)).ToList();
        Check(factionTags.Count >= 19 && unborn.Count == 0,
            $"the {factionTags.Count} insurgencies of the first morning stand on ground of their own" + (unborn.Count > 0 ? ": not " + string.Join(", ", unborn) : ""));
        var day0Wars = campaign.Wars.Where(w => !w.Ended).ToList();
        Console.WriteLine($"INFO scenario 1986 seed {seed}: {day0Wars.Count} wars on the first morning: " + string.Join(", ", day0Wars.Select(w => w.Name)));
        Check(day0Wars.Count >= 22, $"some twenty wars are open on the first morning ({day0Wars.Count})");
        var afg = campaign.NationByTag("AFG");
        var mujahideen = campaign.NationByTag("MJH");
        var afghanWar = day0Wars.FirstOrDefault(w => w.Involves(afg.Id) && w.Involves(mujahideen.Id));
        Check(afghanWar is not null && afghanWar.Opposes(afg.Id, mujahideen.Id) && afghanWar.Involves(sov.Id) && !afghanWar.Opposes(sov.Id, afg.Id) &&
              afghanWar.Opposes(sov.Id, mujahideen.Id), "the Soviet-Afghan war is open, the Union fighting the mujahideen on Kabul's side");
        bool InAfghanistan(Army army)
        {
            var column = Math.Clamp((int)((army.Longitude + 180f) / 360f * map.Width), 0, map.Width - 1);
            var row = Math.Clamp((int)((90f - army.Latitude) / 180f * map.Height), 0, map.Height - 1);
            var owner = map.ProvinceToNation[map.CellToProvince[row * map.Width + column]];
            return owner == afg.MapIndex || owner == mujahideen.MapIndex;
        }
        var sovietInAfghanistan = campaign.Armies.Count(a => a.NationId == sov.Id && InAfghanistan(a));
        Check(sovietInAfghanistan >= 4, $"Soviet formations stand in Afghanistan on the first morning ({sovietInAfghanistan})");
        var sovietAll = campaign.Armies.Count(a => a.NationId == sov.Id);
        Check(sovietInAfghanistan * 2 <= sovietAll, $"most of the Soviet army is not in Afghanistan ({sovietInAfghanistan} of {sovietAll} formations are)");
        foreach (var (government, ally) in new[] { ("KHM", "VNM"), ("AGO", "CUB") })
        {
            var war = day0Wars.FirstOrDefault(w => w.CivilConflict && w.Involves(campaign.NationByTag(government).Id));
            Check(war is not null && war.Involves(campaign.NationByTag(ally).Id), $"{ally} fights {government}'s civil war on the government's side");
        }
        var movements1986 = new[] { "solidarity", "anc_1986", "opm", "fretilin", "plo_1986", "hezbollah_1986" };
        var missingMovements = movements1986.Where(id => !campaign.Nations.Any(n => n.Movement?.Id == id)).ToList();
        Check(missingMovements.Count == 0, "Solidarity, the ANC, the OPM, FRETILIN, the PLO and Hezbollah are movements" +
                                           (missingMovements.Count > 0 ? ": missing " + string.Join(", ", missingMovements) : ""));
        var leaked = campaign.Nations.Where(n => n.Movement?.Id is "tehrik_i_taliban_pakistan" or "iswap" or "chechen_republic_of_ichkeria" or "hamas" or "hezbollah" or "islamic_state" or "kataib_hezbollah")
            .Select(n => n.Movement.Id).ToList();
        Check(leaked.Count == 0, "2024's movements (TTP, ISWAP, Ichkeria, Hamas, ISIS, 2024 Hezbollah) are not founded in 1986" +
                                 (leaked.Count > 0 ? ": " + string.Join(", ", leaked) : ""));
        var lbn = campaign.NationByTag("LBN");
        var lbBi = campaign.States.FirstOrDefault(s => s.Id == "lb_bi");
        Check(lbn is not null && lbBi is not null && lbBi.NationId == "LBN" && campaign.HasOwnedLand(lbn),
            "Lebanon keeps all of Lebanon on Day 0 while Hezbollah operates as an armed movement");

        // Primary cultures: every country, faction and movement resolves to a real culture from DemographyCatalog (never Sov/Ddr/Csk/Yug).
        var badCultures = campaign.Nations
            .Where(n => campaign.HasOwnedLand(n) || n.Movement is { Dissolved: false })
            .Select(n => (n.Tag, Cul: DemographyCatalog.PrimaryCulture(n.Tag)))
            .Where(x => DemographyCatalog.Culture(x.Cul) is null)
            .Select(x => $"{x.Tag}->{x.Cul}")
            .ToList();
        Check(badCultures.Count == 0,
            "every country, faction and movement in 1986 has a valid primary culture" +
            (badCultures.Count > 0 ? ": " + string.Join(", ", badCultures.Take(12)) : ""));
        Check(DemographyCatalog.PrimaryCulture(sov.Tag) == "russian" &&
              DemographyCatalog.PrimaryCulture(ddr.Tag) == "german" &&
              DemographyCatalog.PrimaryCulture(csk.Tag) == "czech" &&
              DemographyCatalog.PrimaryCulture(yug.Tag) == "serbian" &&
              DemographyCatalog.PrimaryCulture(ymd.Tag) == "arab_yemeni",
            "SOV/DDR/CSK/YUG/YMD primary cultures are real peoples, not country tags");

        // Historical 1986 & anti-placeholder flags across countries and movements.
        var expectedFlags = new (string Tag, string[] AllowedSprites)[]
        {
            ("SOV", new[] { "flag_formable_soviet_union", "flag_sov" }),
            ("CSK", new[] { "flag_formable_czechoslovakia", "flag_csk" }),
            ("DDR", new[] { "flag_deu_communism", "flag_ddr" }),
            ("YUG", new[] { "flag_yug_communism", "flag_yug", "flag_formable_yugoslavia_communism" }),
            ("YMD", new[] { "flag_yem_communism", "flag_ymd" }),
            ("CHN", new[] { "flag_chn" }),
            ("LAO", new[] { "flag_lao" }),
            ("HZB", new[] { "flag_hzb" }),
            ("ZAF", new[] { "flag_zaf_traditionalism" }),
            ("ETH", new[] { "flag_eth_1986" }),
            ("IRQ", new[] { "flag_irq_one_party_state" }),
            ("HUN", new[] { "flag_hun" }),
            ("KHM", new[] { "flag_khm_1986" }),
            ("ANT", new[] { "flag_ant" }),
            ("PCI", new[] { "flag_pci" }),
            ("HKG", new[] { "flag_hkg_1986" }),
            ("YEM", new[] { "flag_yem_1986" }),
            ("BHR", new[] { "flag_bhr_1986" }),
            ("MAC", new[] { "flag_prt" }),
            ("MLI", new[] { "flag_mli" }),
            ("LSO", new[] { "flag_lso_1966" }),
            // The insurgencies and movements fly their own banners, not a people's template or their enemy's flag.
            ("UNI", new[] { "flag_uni" }),
            ("ANC", new[] { "flag_anc" }),
            ("SPL", new[] { "flag_spl" }),
            ("FML", new[] { "flag_fml" }),
            ("SNP", new[] { "flag_snp" }),
            ("EPL", new[] { "flag_epl" }),
            ("FRC", new[] { "flag_frc" }),
            ("FRT", new[] { "flag_frt" }),
            ("RNM", new[] { "flag_rnm" }),
            ("URN", new[] { "flag_urn" }),
            ("NRA", new[] { "flag_nra" })
        };
        foreach (var (tag, allowed) in expectedFlags)
        {
            var n = campaign.NationByTag(tag);
            var resolved = FlagCatalog.Resolve(campaign, n!);
            Check(n is not null && allowed.Contains(resolved, StringComparer.Ordinal),
                $"1986 flag for {tag} is historical ({resolved})");
        }
        var provFallbacks = campaign.Nations
            .Where(n => (campaign.HasOwnedLand(n) || n.Movement is { Dissolved: false }) &&
                        (string.IsNullOrEmpty(FlagCatalog.Resolve(campaign, n)) ||
                         FlagCatalog.NeedsRegionalBanner(campaign, n, FlagCatalog.Resolve(campaign, n))))
            .Select(n => $"{n.Tag}->{FlagCatalog.Resolve(campaign, n)}")
            .ToList();
        Console.WriteLine($"INFO scenario 1986 provisional/fallback flags ({provFallbacks.Count}): {string.Join(", ", provFallbacks.Take(20))}");

        // The Union, the GDR and Yugoslavia fly their state flags while communist and change them with their
        // politics: the tricolour of 1991, the Empire's flag, the black-red-gold, the Kingdom's tricolour.
        var politicalFlags = new (Nation Nation, string Government, string Ideology, string Expected)[]
        {
            (sov, "one_party_state", "communism", "flag_sov"),
            (sov, "parliamentary_republic", "liberalism", "flag_sov_liberalism"),
            (sov, "presidential_republic", "nationalism", "flag_sov_nationalism"),
            (sov, "absolute_monarchy", "conservatism", "flag_sov_conservatism"),
            (sov, "absolute_monarchy", "socialism", "flag_sov_absolute_monarchy"),
            (sov, "theocracy", "theocratic_rule", "flag_sov_theocratic_rule"),
            (ddr, "one_party_state", "communism", "flag_ddr"),
            (ddr, "parliamentary_republic", "social_democracy", "flag_ddr_social_democracy"),
            (ddr, "presidential_republic", "nationalism", "flag_ddr_nationalism"),
            (yug, "one_party_state", "communism", "flag_yug_communism"),
            (yug, "parliamentary_republic", "liberalism", "flag_yug_liberalism")
        };
        foreach (var (nation, government, ideology, expected) in politicalFlags)
        {
            var flag = FlagCatalog.ResolvePreview(campaign, nation, government, ideology);
            Check(flag == expected, $"{nation.Tag} as {ideology}, {government} flies {expected} ({flag})");
        }

        // And it is called what it has become: the Union of Sovereign States, the Russian Empire, the Soviet Union again.
        CountryNames.Remember(campaign);
        var (sovIdeology, sovGovernment) = (sov.Ideology, sov.Government);
        string liberalName, empireName;
        try
        {
            (sov.Ideology, sov.Government) = ("liberalism", "parliamentary_republic");
            liberalName = CountryNames.Resolve(sov, false);
            (sov.Ideology, sov.Government) = ("traditionalism", "absolute_monarchy");
            empireName = CountryNames.Resolve(sov, false);
        }
        finally { (sov.Ideology, sov.Government) = (sovIdeology, sovGovernment); }
        Check(liberalName == Loc.Get("country.SOV.ideology.liberalism.name") &&
              empireName == Loc.Get("country.SOV.government.absolute_monarchy.name") &&
              CountryNames.Resolve(sov, false) == Loc.Get("country.SOV.name"),
            $"the Soviet Union's name follows its politics ({liberalName}; {empireName}; {CountryNames.Resolve(sov, false)})");

        // Every country, faction and movement of this world reads in Russian, in the names of 1986.
        var spoken = Loc.Language;
        try
        {
            Loc.Language = "russian";
            var latin = campaign.Nations.Where(n => (n.Movement is { Dissolved: false } || campaign.HasOwnedLand(n)) && !n.DisplayName.Any(c => c is >= 'А' and <= 'я' or 'ё' or 'Ё'))
                .Select(n => $"{n.Tag} '{n.DisplayName}'").ToList();
            Check(latin.Count == 0, "every country, faction and movement has a Russian name" + (latin.Count > 0 ? ": " + string.Join(", ", latin.Take(12)) : ""));
            Check(deu.DisplayName == "ФРГ" && ddr.DisplayName == "ГДР" && campaign.NationByTag("YEM").DisplayName == "Северный Йемен" &&
                  campaign.NationByTag("COD").DisplayName == "Заир" && yug.DisplayName == "Югославия",
                $"1986's names: {deu.DisplayName}, {ddr.DisplayName}, {campaign.NationByTag("YEM").DisplayName}, {campaign.NationByTag("COD").DisplayName}, {yug.DisplayName}");
        }
        finally { Loc.Language = spoken; }

        // 6. January 1986 as it happened, then a year. Aden: on the 13th the party splits and the Ismail
        // wing takes the state by the 24th. Kampala: the National Resistance Army takes it on the 26th.
        var openingLands = OpeningLands(campaign);
        var alive = openingLands.Count;
        var started = DateTime.UtcNow;
        var uga = campaign.NationByTag("UGA");
        var early = ScenarioWorldCheck.Run(campaign, 12);
        Check(early is null && campaign.Date.Day == 13 && campaign.Date.Month == 1, $"twelve days run to 13 January ({campaign.Date.Display()}): {early}");
        var lnf = campaign.NationByTag("LNF");
        Check(lnf is not null && campaign.HasOwnedLand(lnf) && lnf.SecededFromId == lbn.Id &&
              campaign.HasOwnedLand(lbn) &&
              campaign.Wars.Any(w => !w.Ended && w.CivilConflict && w.Name == "Lebanese Civil War" && w.Opposes(lbn.Id, lnf.Id)),
            "on Day 1 (1986-01-02) the January 1986 Lebanese Civil War faction (LNF) stands alongside LBN while HZB remains an armed movement");
        var ysp = campaign.NationByTag("YSP");
        Check(ysp is not null && campaign.HasOwnedLand(ysp) && ysp.SecededFromId == ymd.Id &&
              campaign.Wars.Any(w => !w.Ended && w.CivilConflict && w.Name == "South Yemen Civil War" && w.Opposes(ymd.Id, ysp.Id)),
            "on 13 January South Yemen's ruling party splits and its civil war opens");
        var january = ScenarioWorldCheck.Run(campaign, 18);
        Check(january is null, "January runs to its end without a fault: " + january);
        Check(ysp is not null && campaign.HasOwnedLand(ysp) && !campaign.HasOwnedLand(ymd) && Rulers.HeadOfState(campaign, ysp).Name == "Ali Salim al-Beidh" &&
              campaign.Wars.All(w => w.Ended || !(w.Involves(ymd.Id) && w.Involves(ysp.Id))),
            "by the end of January the Ismail wing holds South Yemen and Ali Nasir's government is gone from it");
        var nra = campaign.NationByTag("NRA");
        Check(nra is not null && campaign.HasOwnedLand(nra) && !campaign.HasOwnedLand(uga) && Rulers.HeadOfState(campaign, nra).Name == "Yoweri Museveni",
            "on 26 January the National Resistance Army takes Kampala and Museveni governs Uganda");
        var day30Wars = campaign.Wars.Count(w => !w.Ended);
        Console.WriteLine($"INFO scenario 1986 seed {seed}: {day30Wars} wars open on day 30");
        // A raw count of all wars rewarded unrelated new conflicts. Check the original
        // fronts by identity, including all interstate conflicts. Small insurgencies
        // may lose their territory and continue as underground movements.
        Check(campaign.HasOwnedLand(bhutan), "Bhutan retains land after the first subject reviews");
        var continuing = day0Wars.Where(w => campaign.Wars.Any(current => current.Id == w.Id && !current.Ended)).ToList();
        foreach (var front in new[] { "Iran-Iraq War", "Chadian-Libyan Conflict", "Western Sahara War",
                     "Soviet-Afghan War", "Angolan Civil War",
                     "Mozambican Civil War", "Second Sudanese Civil War", "Eritrean War of Independence" })
            Check(continuing.Any(w => w.Name == front), $"the original {front} is still open on day 30");
        // The Cambodian opposition starts on two provinces. A military defeat can
        // close its front, but a broken history link must not silently erase the war.
        var cambodia = day0Wars.Single(w => w.Name == "Cambodian-Vietnamese War");
        Check(continuing.Contains(cambodia) || (cambodia.Ended && cambodia.CivilConflict &&
              !campaign.HasOwnedLand(campaign.NationById(cambodia.DefenderId))),
            "the Cambodian front persists unless the insurgents have lost their territory");
        Check(day0Wars.Where(w => !w.CivilConflict).All(continuing.Contains),
            "none of the opening interstate wars has ended early");
        // Lebanon and South Yemen enter from dated history after the opening tick.
        // Include only active historical fronts or their surviving underground
        // movements. An unrelated new AI war cannot make up a missing front.
        var dated = campaign.Wars.Count(w => !w.Ended && w.CivilConflict && !day0Wars.Contains(w) &&
            (w.Opposes(lbn.Id, lnf.Id) || w.Opposes(ymd.Id, ysp.Id)));
        var underground = day0Wars.Where(w => !continuing.Contains(w) && w.CivilConflict)
            .Select(w => campaign.NationById(w.DefenderId))
            .Where(n => n?.Movement is { Dissolved: false, Landless: true } && !campaign.HasOwnedLand(n))
            .Distinct().Count();
        Check(continuing.Count + dated + underground >= 15,
            $"at least fifteen historical conflicts persist on day 30 ({continuing.Count} opening wars, {dated} dated wars, {underground} underground movements)");
        Check(campaign.Armies.Count(a => a.NationId == sov.Id && InAfghanistan(a)) >= 4, "the Soviet army is still in Afghanistan on day 30");
        var fault = ScenarioWorldCheck.Run(campaign, Math.Max(0, days - 30));
        Check(fault is null, $"seed {seed}: {days} days run without a fault ({(DateTime.UtcNow - started).TotalSeconds:0} s): {fault}");
        var after = campaign.Nations.Count(n => n.Movement is null && campaign.HasOwnedLand(n));
        Console.WriteLine($"INFO scenario 1986 seed {seed}: fingerprint after {days} days {CampaignFingerprint.Of(campaign)}; " +
                          $"{alive} countries with land on the first morning, {after} after; {campaign.Wars.Count(w => !w.Ended)} wars open");
        CheckContinuity(campaign, roster, openingLands, day0Wars);
        Check(new[] { "SOV", "USA", "CHN", "DEU", "DDR", "YUG", "IND" }.All(tag => campaign.NationByTag(tag) is { } n && campaign.HasOwnedLand(n)),
            "the Union, the United States, China, both Germanies, Yugoslavia and India still stand");

        // 7. It saves and loads as itself.
        var snapshot = SaveSystem.ExportNetworkSnapshot(campaign, "");
        Campaign.CreateBootstrap(3);
        Check(ScenarioHistory.IsBase, "building 2024 puts the base history back");
        var loaded = SaveSystem.ImportNetworkSnapshot(snapshot, "").Campaign;
        Check(loaded is not null && loaded.OwnWorld && loaded.ScenarioId == Id && loaded.HistoryFolder == Id && loaded.Date.Year == campaign.Date.Year,
            "a save keeps the 1986 world and its date");
        Check(ScenarioHistory.Folder == Id && loaded.NationByTag("SOV") is not null, "and loading it reads 1986's history again");
        Check(DemographyCatalog.PrimaryCulture("SOV") == "russian" &&
              DemographyCatalog.PrimaryCulture("DDR") == "german" &&
              DemographyCatalog.PrimaryCulture("CSK") == "czech" &&
              DemographyCatalog.PrimaryCulture("YUG") == "serbian",
            "saving and reloading 1986 preserves real primary cultures");
        GermanReunification(seed);
    }

    private static Dictionary<Nation, int[]> OpeningLands(Campaign campaign)
    {
        var map = campaign.ProvinceMap;
        var land = Enumerable.Range(1, map.ProvinceCount)
            .Where(p => !map.WaterByProvince[p]).ToLookup(p => (int)map.ProvinceToNation[p]);
        return campaign.Nations.Where(n => n.Movement is null && campaign.HasOwnedLand(n))
            .ToDictionary(n => n, n => land[n.MapIndex].ToArray());
    }

    private static void CheckContinuity(Campaign campaign, List<string> roster,
        Dictionary<Nation, int[]> opening, List<StrategicWar> initialWars)
    {
        // A newly released country cannot cover a lost member of the authored roster.
        // Even voluntary accessions count as losses in this stricter, identity-based check.
        var original = opening.Keys.Where(n => roster.Contains(n.Tag)).ToArray();
        var lost = original.Where(n => n.Movement is not null || !campaign.HasOwnedLand(n)).ToArray();
        Check(original.Length == roster.Count && 100 * lost.Length <= 5 * original.Length,
            $"at least 95% of the {original.Length} opening roster countries still have land, lost: {string.Join(", ", lost.Select(n => n.Tag))}");

        // Check the wider opening cohort by identity as well. A faction may hand
        // all of its land back to its own government in a resolved civil war.
        // Neither newly released states nor a foreign conqueror can take its place.
        var joined = lost.Where(n => JoinedByTreaty(campaign, n, opening[n])).ToArray();
        var missingFactions = opening.Keys.Except(original)
            .Where(n => n.Movement is not null || !campaign.HasOwnedLand(n))
            .Where(n => !RejoinedParent(campaign, n, opening[n], initialWars)).ToArray();
        var missing = lost.Length - joined.Length + missingFactions.Length;
        Check(100 * missing <= 5 * opening.Count,
            $"opening countries and fronts accounted for: {opening.Count - missing}/{opening.Count}, signed unions: {string.Join(", ", joined.Select(n => n.Tag))}, missing factions: {string.Join(", ", missingFactions.Select(n => n.Tag))}");
    }

    private static bool RejoinedParent(Campaign c, Nation faction, int[] land, List<StrategicWar> initialWars)
    {
        if (land.Length == 0 || c.NationById(faction.SecededFromId) is not { } parent) return false;
        return initialWars.Any(w => w.CivilConflict && w.Ended && w.WinnerId == parent.Id && w.Opposes(faction.Id, parent.Id))
            && land.All(p => c.ProvinceMap.ProvinceToNation[p] == parent.MapIndex);
    }

    private static bool JoinedByTreaty(Campaign campaign, Nation country, int[] provinces)
    {
        if (provinces.Length == 0 || !campaign.Fallen.Contains(country.Id)) return false;
        var owner = campaign.ProvinceMap.ProvinceToNation;
        var founder = campaign.NationByMapIndex(owner[provinces[0]]);
        if (founder is null || founder.Id == country.Id || founder.FormedNationDay <= 0 ||
            founder.FormedNationDay > campaign.ElapsedDays || string.IsNullOrEmpty(founder.FormedNationId)) return false;
        var key = PeacefulFormation.ConsentKey(founder.Id, founder.FormedNationId);
        if (!country.DecisionAvailableDay.TryGetValue(key, out var until) || until <= founder.FormedNationDay ||
            until - campaign.Defines.UnionConsentDays > founder.FormedNationDay) return false;
        if (campaign.Wars.Any(w => w.Opposes(country.Id, founder.Id))) return false;
        return provinces.All(p => owner[p] == founder.MapIndex);
    }

    /// <summary>
    /// Germany one country again (scenarios/1986/content/common/formable_nations): a state of the 1986 world
    /// both Germanies may proclaim, closed while the other one stands, open to the Federal Republic once it
    /// holds the GDR's ground, and the state it founds is called Germany and flies the black-red-gold.
    /// </summary>
    private static void GermanReunification(int seed)
    {
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == Id);
        var campaign = ScenarioLibrary.Create(entry, seed);
        new ModLoader().ApplyCampaignData(campaign);
        ScenarioWorldCheck.AttachMap(campaign, out _);
        var unity = FormableNations.Find("german_reunification");
        var west = campaign.NationByTag("DEU");
        var east = campaign.NationByTag("DDR");
        Check(unity is not null && west is not null && east is not null &&
              FormableNations.Eligible(campaign, west, unity) && FormableNations.Eligible(campaign, east, unity) &&
              FormableNations.Land(campaign, west, unity).Length > 0 &&
              !FormableNations.CanForm(campaign, west, unity) && !FormableNations.CanForm(campaign, east, unity),
            "German reunification is a state of 1986 either Germany may proclaim, closed while the other one stands");

        // The Federal Republic takes the GDR's ground whole (a treaty of accession or a war, it does not matter here).
        var map = campaign.ProvinceMap;
        foreach (var state in campaign.States.Where(s => s.NationMapIndex == east.MapIndex).ToList())
        {
            state.NationMapIndex = west.MapIndex;
            state.NationId = west.Tag;
        }
        for (var province = 1; province <= map.ProvinceCount; province++)
        {
            if (map.ProvinceToNation[province] == east.MapIndex) map.ProvinceToNation[province] = (ushort)west.MapIndex;
            if (campaign.ProvinceController[province] == east.MapIndex) campaign.ProvinceController[province] = (ushort)west.MapIndex;
        }
        campaign.InvalidateStateIndex();
        west.Stability = Math.Max(west.Stability, 0.6f);
        west.Treasury = Math.Max(west.Treasury, west.Gdp);
        Check(FormableNations.CanForm(campaign, west, unity), "holding both, the Federal Republic may proclaim Germany");
        west.FormedNationId = unity.Id;
        CountryNames.InvalidateDisplayNames();
        Check(CountryNames.Resolve(west, false) == Loc.Get("formable.german_reunification.name") &&
              FlagCatalog.Resolve(campaign, west) == "flag_formable_german_reunification",
            $"the united state is called Germany and flies the black-red-gold ({CountryNames.Resolve(west, false)}, {FlagCatalog.Resolve(campaign, west)})");
    }

    /// <summary>
    /// A world written on the map before Berlin was cut (34,138 provinces) opens on the map as it is: the two new
    /// provinces take the owner and controller of the ones most of their ground was.
    /// </summary>
    private static void OldSaveCarriesOver()
    {
        var world = Campaign.CreateBootstrap(42);
        ScenarioWorldCheck.AttachMap(world, out _);
        var node = System.Text.Json.Nodes.JsonNode.Parse(SaveSystem.ExportScenarioJson(world, "berlin_old"))!.AsObject();
        string Key(string name) => node.First(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Key;
        const int Old = 34138;
        node[Key("ProvinceCount")] = Old;
        foreach (var array in new[] { "ProvinceOwner", "ProvinceState", "ProvinceController", "ProvinceOccupation" })
        {
            var values = node[Key(array)]!.AsArray();
            while (values.Count > Old + 1) values.RemoveAt(values.Count - 1);
        }
        foreach (var army in node[Key("Armies")]!.AsArray())
        {
            var at = army!.AsObject().FirstOrDefault(p => p.Key.Equals("ProvinceId", StringComparison.OrdinalIgnoreCase));
            if (at.Value is not null && at.Value.GetValue<int>() > Old) army[at.Key] = 14419;
        }
        node.Remove(Key("ScenarioTerritories"));
        var opened = SaveSystem.ImportScenarioJson(node.ToJsonString(), "berlin_old", 34140);
        ScenarioWorldCheck.AttachMap(opened, out _);
        var topology = opened.ProvinceMap;
        Check(topology.ProvinceCount == 34140 && topology.ProvinceToNation[34139] == topology.ProvinceToNation[14419] &&
              topology.ProvinceToNation[34140] == topology.ProvinceToNation[14273] && topology.ProvinceToNation[34139] > 0 &&
              opened.ProvinceController[34140] == opened.ProvinceController[14273],
            "a world written before Berlin was cut opens on the new map, the Berlins taking their old provinces' owners");
        ScenarioHistory.UseBase();
    }

    /// <summary>The tags of history/countries/1986/00_roster.csv.</summary>
    private static List<string> RosterTags()
    {
        var path = GameDataLoader.DataFiles("history", "countries", Id).FirstOrDefault(f => Path.GetFileName(f) == "00_roster.csv")
                   ?? Path.Combine(GameDataLoader.DataFolder("history", "countries", Id) ?? "", "00_roster.csv");
        return File.ReadLines(path)
            .Where(line => line.Length > 0 && !line.StartsWith('#') && !line.StartsWith("tag,", StringComparison.Ordinal))
            .Select(line => line.Split(',')[0].Trim())
            .Where(tag => tag.Length > 0)
            .ToList();
    }

    /// <summary>Every head of state history/countries/1986/25_rulers.json writes, by tag.</summary>
    private static Dictionary<string, string> AuthoredHeads()
    {
        var heads = new Dictionary<string, string>(StringComparer.Ordinal);
        var folder = GameDataLoader.DataFolder("history", "countries", Id);
        using var document = StructuredData.ReadDocument(Path.Combine(folder ?? "", "25_rulers.json"));
        foreach (var country in document.RootElement.EnumerateObject())
            if (country.Value.ValueKind == JsonValueKind.Object && country.Value.TryGetProperty("head_of_state", out var name) &&
                name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } person)
                heads[country.Name] = person;
        return heads;
    }
}
