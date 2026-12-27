using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

/// <summary>
/// A country's own hand among its people across a border.
///
/// What the tests hold to: only our own peoples count, and only where they are enough of the
/// region to be worth the risk; the operation writes into state other systems already read -
/// regional unrest, the pair's grievance, a movement's hidden fighters - rather than a counter
/// of its own; it costs what it says, and it is refused in a sentence when it cannot be done;
/// and two worlds with the same seed make the same decision about being caught.
/// </summary>
static class KinStatecraftTests
{
    static void Check(bool done, string label)
    {
        if (!done) throw new Exception("kin statecraft: " + label);
        Console.WriteLine("PASS kin statecraft: " + label);
    }

    const string MovementId = "kin_test_movement";

    static void DeclareCatalog()
    {
        MovementCatalog.ResetCatalog();
        using var document = JsonDocument.Parse("""
        {
          "kin_test_movement": {
            "tag": "KTM", "name": "Kin test rising", "description": "fixture",
            "colour": "#a05050", "peoples": ["english"], "headquarters": "k_1",
            "homeland": ["k_1"], "support": { "k_1": 0.4 },
            "treasury": 1, "cadres": 2000, "legitimacy": 0.3,
            "government": "provisional_government", "ideology": "nationalism",
            "traits": ["armed_wing"],
            "start_active": false
          }
        }
        """);
        MovementCatalog.Merge(document.RootElement, null);
        // The fixture countries are not in history/countries, so who they are for has to be
        // said out loud: english is ours, french is the host's.
        DemographyCatalog.Declare("KAA", new[] { "english" });
        DemographyCatalog.Declare("KHB", new[] { "french" });
    }

    /// <summary>
    /// k_0 is ours and k_1 is the host's, on a border the two share. k_1's people are mostly
    /// the host's own, with a share of ours: enough to work, not enough to be the region.
    /// </summary>
    static Campaign Fixture(out Nation ours, out Nation host, out ScenarioState abroad, out ScenarioState home,
        float ourShareAbroad = 0.3f, bool withMovement = false, float oursTreasury = 5f, float ourManpower = 20_000f,
        float ourPoliticalPoints = 20f)
    {
        var c = new Campaign(20261029) { ScenarioId = "kin_statecraft_fixture" };
        ours = c.AddNation(new Nation
        {
            Tag = "KAA", Name = "Kinland", MapIndex = 601, Population = 4_000_000, Gdp = 400f,
            Treasury = oursTreasury, ManpowerReserve = ourManpower, Stability = .8f, WarSupport = .7f,
            PoliticalPoints = ourPoliticalPoints,
            Government = "parliamentary_republic", Ideology = "liberalism"
        });
        host = c.AddNation(new Nation
        {
            Tag = "KHB", Name = "Hostland", MapIndex = 602, Population = 6_000_000, Gdp = 600f,
            Treasury = 40f, Stability = .8f, Government = "parliamentary_republic", Ideology = "liberalism"
        });
        home = new ScenarioState { Id = "k_0", Name = "Kinland Proper", MapIndex = 3101, NationMapIndex = 601, Population = 4_000_000 };
        home.PopulationGroups.Add(new PopulationGroup { Culture = "english", Religion = "protestant", Size = 4_000_000 });
        abroad = new ScenarioState { Id = "k_1", Name = "Marches", MapIndex = 3102, NationMapIndex = 602, Population = 2_000_000 };
        var ourSize = (long)Math.Round(2_000_000 * ourShareAbroad);
        if (ourSize > 0) abroad.PopulationGroups.Add(new PopulationGroup { Culture = "english", Religion = "protestant", Size = ourSize });
        abroad.PopulationGroups.Add(new PopulationGroup { Culture = "french", Religion = "catholic", Size = 2_000_000 - ourSize });
        c.States.Add(home);
        c.States.Add(abroad);

        // Two blocks of provinces side by side: the border the volunteers have to be able to walk.
        const int width = 32, height = 8;
        var states = new ushort[width * height];
        var owners = new ushort[states.Length];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var cell = y * width + x;
                var left = x < 16;
                states[cell] = (ushort)(left ? 3101 : 3102);
                owners[cell] = (ushort)(left ? 601 : 602);
            }
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, height, _ => false));
        ours.CapitalStateMapIndex = 3101;
        host.CapitalStateMapIndex = 3102;
        c.ConfigureSinglePlayer(ours.Id);

        if (withMovement)
        {
            Movements.Activate(c, MovementCatalog.Of(MovementId));
            var movement = c.NationByTag("KTM");
            if (movement?.Movement is { } state) state.Support[3102] = 0.4f;
        }
        return c;
    }

    // Both scans run on this thread with interned culture names, just like
    // opening two scenarios in one game process. A country can be absent or
    // turn up at a different index in the second scenario.
    private static void CheckRosterSwitch()
    {
        static Campaign Roster(params string[] tags)
        {
            var campaign = new Campaign(42);
            foreach (var tag in tags)
                campaign.AddNation(new Nation { Tag = tag, Name = tag, MapIndex = tag == "KAA" ? 601 : 602 });
            var region = new ScenarioState { Id = "abroad", MapIndex = 3101, NationMapIndex = 601, Population = 1000 };
            region.PopulationGroups.Add(new PopulationGroup { Culture = "french", Size = 1000 });
            campaign.States.Add(region);
            return campaign;
        }
        var first = Roster("KAA", "KHB");
        var lone = Roster("KAA");
        var reversed = Roster("KHB", "KAA");
        Check(KinStatecraft.ScanSummary(first).Contains("1:KAA@3101=1"), "the second country can claim the foreign group");
        Check(KinStatecraft.ScanSummary(lone) == "candidates=0 []", "a smaller roster drops the previous claimant");
        Check(KinStatecraft.ScanSummary(reversed).Contains("0:KAA@3101=1"), "a reordered roster finds the claimant by its own id");
    }

    static void CheckLocalMovement(Campaign c, Nation sponsor, Nation host, Nation born, ScenarioState abroad, ScenarioState home)
    {
        var state = born.Movement;
        var sourceReport = MovementReportPrivacy.Founding(true, abroad.DisplayName, sponsor.DisplayName);
        Check(!state.LastReport.Contains(sponsor.DisplayName) &&
            !c.Chronicle.Read(host.Id, sponsor.Id, false).Any(e => e.Kind == "proxy_founded"),
            "an undiscovered founding stores a public notice without the sponsor");
        var source = Movements.BaseDefinitionOf(born);
        Check(source is not null && source.Id == state.Id && source.Tag == born.Tag &&
            source.Peoples.SequenceEqual(state.Peoples) && source.Homeland.SequenceEqual(state.Homeland) &&
            source.Sponsors.Count == 0 && source.RecognisedBy.Count == 0 && source.Support.Count == 0,
            "a local charter uses the recorded people and homeland without inventing sponsorship or support");
        Check(ReferenceEquals(source, Movements.DefinitionOf(born)) &&
            MovementReach.CanClaimTerritory(c, born, abroad) && !MovementReach.CanClaimTerritory(c, born, home),
            "ordinary territorial rules permit its homeland, not the sponsor's land");
        var prior = Loc.Language;
        try
        {
            var stamp = CampaignFingerprint.Of(c);
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                var name = born.DisplayName;
                Check(name == Loc.Format("Movement · {0}", Loc.Get(abroad.Name)) &&
                    !name.Contains(sponsor.Name) && !name.Contains(sponsor.Tag) && !name.Contains(born.Tag),
                    language + " civic name identifies the locality without disclosing the sponsor");
            }
            Check(CampaignFingerprint.Of(c) == stamp, "presentation and definition lookups do not mutate a campaign");
        }
        finally { Loc.Language = prior; }

        var savedId = state.Id;
        state.Id = "unloaded_mod";
        Check(Movements.DefinitionOf(born) is null, "an unknown movement id does not create a local charter");
        state.Id = savedId;
        var people = state.Peoples[0];
        state.Peoples[0] = "unrelated";
        Check(Movements.DefinitionOf(born) is null, "a matching tag without matching peoples is insufficient");
        state.Peoples[0] = people;
        var originalName = born.FoundNameId;
        born.FoundNameId = "";
        Check(Movements.DefinitionOf(born) is null, "an incomplete identity cannot activate a missing definition");
        born.FoundNameId = originalName;

        var cash = sponsor.Treasury;
        var pledged = state.SponsoredBy[sponsor.Id];
        MovementRules.Week(c, born);
        Check(state.SponsorsWeekly > 0 && Math.Abs(state.SponsorsWeekly - pledged / 52f) < 1e-6f &&
            Math.Abs(cash - sponsor.Treasury - state.SponsorsWeekly) < 2e-6f,
            "the weekly movement tick transfers its existing pledge exactly once");
        state.SponsoredBy.Clear();
        MovementRules.Week(c, born);
        Check(state.SponsorsWeekly == 0 && Movements.DefinitionOf(born) is not null,
            "the local charter survives withdrawal of its donor");

        // A legacy save already holds the translated founding line.
        state.LastReport = sourceReport;
        Movements.Activate(c, MovementCatalog.Of(MovementId));
        using var buffer = new System.IO.MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var loaded = SaveSystem.ReadBinary(buffer).Restore();
        var restored = loaded.NationById(born.Id);
        Check(Movements.DefinitionOf(loaded.NationByTag("KTM"))?.Id == MovementId &&
            Movements.DefinitionOf(restored)?.Homeland.Single() == abroad.Id && restored.DisplayName == born.DisplayName &&
            restored.Movement.SponsoredBy.Count == 0 && restored.FoundNameId == born.FoundNameId,
            "a mixed binary save restores authored and generated movements independently");
        Check(MovementReportPrivacy.Visible(loaded, restored, false) == sourceReport,
            "the founder retains the private receipt even after funding stops");
        loaded.ConfigureSinglePlayer(host.Id);
        Check(MovementReportPrivacy.Visible(loaded, restored, false) != sourceReport &&
            MovementReportPrivacy.Visible(loaded, restored, true) == sourceReport,
            "the host cannot read the legacy sponsor notice, the movement or observer can");
        foreach (var language in Loc.Languages)
        {
            var message = Loc.TextIn(language, "Founded in {0}, with {1} behind it.");
            restored.Movement.LastReport = string.Format(message, "Marches", "Undisclosed donor");
            Check(!MovementReportPrivacy.Visible(loaded, restored, false).Contains("Undisclosed donor") &&
                restored.Movement.LastReport.Contains("Undisclosed donor"),
                "legacy " + language + " founding notice is filtered without rewriting the save");
        }
        restored.Movement.LastReport = "Founded in Marches, with a full assembly attending.";
        Check(MovementReportPrivacy.Visible(loaded, restored, false) == restored.Movement.LastReport,
            "an ordinary notice sharing the opening words remains visible");
        restored.Movement.LastReport = sourceReport;
        loaded.Chronicle.Record(loaded, "proxy_founded_exposed", sponsor.Id, host.Id, abroad.DisplayName);
        Check(MovementReportPrivacy.Visible(loaded, restored, false) == sourceReport,
            "an actual public disclosure about the same place and actor remains visible");
        var legitimacy = restored.Movement.Legitimacy;
        MovementRules.Week(loaded, restored);
        Check(restored.Movement.Legitimacy != legitimacy, "the restored local movement still has a weekly review");
        MovementFall.Dissolve(loaded, restored, "test", record: false);
        loaded.Defines.RetireDeadAfterDays = 1;
        DomesticCrisesTests.Day(loaded, loaded.ElapsedDays + 2);
        LongCampaign.Run(loaded);
        Check(restored.RetiredDay >= 0 && Movements.HasKinRecord(restored) && restored.DisplayName == born.DisplayName,
            "retiring a dissolved movement preserves its founding record");

        var custom = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            [savedId] = new { tag = born.Tag, name = "Authored override", start_active = false }
        });
        MovementCatalog.Merge(custom, null);
        Check(Movements.BaseDefinitionOf(born) == MovementCatalog.Of(savedId) &&
            Movements.DefinitionOf(born)?.Name == "Authored override",
            "a mod's exact movement id supersedes the local fallback");
        c.ConfigureSinglePlayer(host.Id);
        Check(MovementReportPrivacy.Visible(c, born, false) == sourceReport,
            "an authored mod notice is not filtered as a generated founding");
        c.ConfigureSinglePlayer(sponsor.Id);
        DeclareCatalog();
        Check(MovementRules.TakeRegion(c, born, abroad, host, settle: false), "a local movement can take its own recorded seat");
        MovementRules.Week(c, born);
        Check(born.Movement is null && born.GraduatedMovementId == savedId && Movements.HasKinOrigin(born, savedId) &&
            c.Homelands[born.Id].Contains(abroad.MapIndex) && !c.Homelands[born.Id].Contains(home.MapIndex) &&
            born.DisplayName != born.Tag && born.DisplayName != Loc.Format("Movement · {0}", Loc.Get(abroad.Name)),
            "graduation preserves provenance and replaces the civic title with the state identity");
    }

    public static void Run()
    {
        try
        {
            DeclareCatalog();
            CheckRosterSwitch();

            // Many cohort rows describe the same culture. Candidate selection must not
            // depend on whether a mod stores 1 row or 1,500 class/sector/religion rows.
            var compact = Fixture(out _, out _, out _, out _);
            var expectedScan = KinStatecraft.ScanSummary(compact);
            var dense = Fixture(out var denseCountry, out _, out var denseRegion, out _);
            var english = denseRegion.PopulationGroups.Where(g => g.Culture == "english").ToArray();
            var people = english.Sum(g => g.Size);
            foreach (var group in english) denseRegion.PopulationGroups.Remove(group);
            for (var row = 0; row < 1500; row++)
                denseRegion.PopulationGroups.Add(new PopulationGroup { Culture = "english",
                    Size = people / 1500 + (row < people % 1500 ? 1 : 0) });
            var denseHash = CampaignFingerprint.Of(dense);
            Check(KinStatecraft.ScanSummary(dense) == expectedScan,
                "splitting identical cultures into 1500 cohort rows preserves exact candidate order, hosts and shares");
            Check(KinStatecraft.LastScanKinEvaluations <= 3,
                "monthly scan evaluates each foreign country/region pair once, not once per cohort");
            Check(CampaignFingerprint.Of(dense) == denseHash, "dense monthly candidate scan changes no saved state or RNG");

        // ---- measuring: ours are ours, theirs are not --------------------------------
        {
            var c = Fixture(out var ours, out var host, out var abroad, out var home);
            var (count, total, share) = KinStatecraft.Kin(c, ours, abroad);
            Check(count == 600_000, "our people in the marches are counted, and only ours");
            Check(total == 2_000_000, "the region's whole population is the denominator");
            Check(Math.Abs(share - 0.3f) < 0.001f, "a share of the region is a share of it");
            var (theirs, _, _) = KinStatecraft.Kin(c, host, home);
            Check(theirs == 0, "the host has no people of its own in our country");
            Check(KinStatecraft.HostOf(c, abroad)?.Id == host.Id, "the ground belongs to whoever holds it");
        }

        // ---- the sentence, not the disabled button -----------------------------------
        {
            var c = Fixture(out var ours, out _, out var abroad, out var home);
            Check(KinStatecraft.Refusal(c, ours, home, "agitate").Length > 0,
                "our own ground has no border to work across, and says so");
            var thin = Fixture(out var oursThin, out _, out var abroadThin, out _, ourShareAbroad: 0.02f);
            var few = KinStatecraft.Refusal(thin, oursThin, abroadThin, "agitate");
            Check(few.Length > 0 && few.Contains("Marches"), "too few of ours is refused, naming the region");
            Check(KinStatecraft.Refusal(c, ours, abroad, "no_such_action").Length > 0,
                "an action nobody has heard of is refused");
        }

        // ---- working them costs what it says and moves what others read --------------
        {
            var c = Fixture(out var ours, out var host, out var abroad, out _);
            var beforeTreasury = ours.Treasury;
            var beforeRadicalism = abroad.Radicalism;
            var beforeGrievance = CampaignDiplomacy.Peek(c, ours.Id, host.Id)?.GrievanceB ?? 0f;
            Check(KinStatecraft.Cost(c, ours, abroad, "agitate") > 0, "an operation is priced by how many of ours are there");
            Check(KinStatecraft.Refusal(c, ours, abroad, "agitate").Length == 0, "nothing refuses it in this world");
            Check(KinStatecraft.Do(c, ours, abroad, "agitate"), "working our kin is done");
            Check(ours.Treasury < beforeTreasury, "the organisers are paid for");
            Check(abroad.Radicalism > beforeRadicalism, "unrest in the region rises, which the secession rules read");
            var afterGrievance = CampaignDiplomacy.Peek(c, ours.Id, host.Id)?.GrievanceB ?? 0f;
            Check(afterGrievance > beforeGrievance, "the host carries a grievance about it");
            Check(KinStatecraft.DaysRemaining(c, ours, abroad, "agitate") > 0,
                "and the network needs time before it is asked again");
            Check(KinStatecraft.Refusal(c, ours, abroad, "agitate").Length > 0,
                "a second operation at once is refused, not silently dropped");
            Check(c.Chronicle.Entries.Any(entry => (entry.Kind ?? "").StartsWith("kin_agitation", StringComparison.Ordinal)),
                "the act is written down where a player can read it");
        }

        // ---- volunteers: only to a rising of our own people, only across a border we share
        {
            var noMovement = Fixture(out var oursNone, out _, out var abroadNone, out _);
            var refused = KinStatecraft.Refusal(noMovement, oursNone, abroadNone, "volunteers");
            Check(KinStatecraft.KinMovement(noMovement, oursNone, abroadNone) is null,
                "nothing of ours is fighting in the marches yet");
            Check(refused.Length > 0 && refused.Contains("Marches"),
                "volunteers are refused without a rising of ours to join (answer was: " + refused + ")");

            var c = Fixture(out var ours, out _, out var abroad, out _, withMovement: true);
            var movement = c.NationByTag("KTM");
            Check(movement?.Movement is not null, "the fixture's rising exists");
            var beforeHidden = movement.Movement.Infiltrated.GetValueOrDefault(abroad.MapIndex);
            var beforeManpower = ours.ManpowerReserve;
            var men = KinStatecraft.Volunteers(c, ours, abroad);
            Check(men >= 1, "somebody is sent even from a small people");
            Check(KinStatecraft.Refusal(c, ours, abroad, "volunteers").Length == 0,
                "a shared border and a rising of ours is enough");
            Check(KinStatecraft.Do(c, ours, abroad, "volunteers"), "the volunteers go");
            var afterHidden = movement.Movement.Infiltrated.GetValueOrDefault(abroad.MapIndex);
            Check(Math.Abs(afterHidden - (beforeHidden + men)) < 0.5f,
                "and are the hidden fighters an uprising is called from");
            Check(ours.ManpowerReserve < beforeManpower, "they are men out of our own reserve");
            Check(c.Chronicle.Entries.Any(entry => (entry.Kind ?? "").StartsWith("kin_volunteers", StringComparison.Ordinal)),
                "crossing the border is written down");
        }

        // ---- a movement of our own people, founded on their ground -------------------
        {
            // Half the region ours: enough for a movement, and none of ours fighting there yet.
            var c = Fixture(out var ours, out var host, out var abroad, out var home, ourShareAbroad: 0.5f,
                oursTreasury: 20f, ourPoliticalPoints: 40f);
            c.Defines.KinProxyDiscovery = 0f;
            Check(KinStatecraft.Refusal(c, ours, abroad, "found_proxy").Length == 0,
                "a firm footing, a shared border and credit are enough to found a movement");
            var before = c.Nations.Count;
            var beforeMovements = 0;
            foreach (var nation in c.Nations) if (nation.Movement is not null) beforeMovements++;
            Check(KinStatecraft.Do(c, ours, abroad, "found_proxy"), "the movement is founded");
            Check(c.Nations.Count == before + 1, "and it is a country in its own right");

            Nation born = null;
            foreach (var nation in c.Nations)
                if (nation.Movement is not null && nation.Id != ours.Id) born = nation;
            Check(born is not null, "it exists as a movement");
            Check(born.Movement.Landless, "holding no ground, like every movement");
            Check(born.DebtInitialized && !born.DebtMechanicActive && born.PublicDebt == 0,
                "a new landless movement has no sovereign account even between finance weeks");
            Check(born.Movement.HeadquartersStateMapIndex == abroad.MapIndex, "with its headquarters in their region");
            Check(born.Movement.SponsoredBy.ContainsKey(ours.Id), "we pay for it");
            Check(born.Movement.RecognisedBy.Contains(ours.Id), "and recognise it");
            Check(born.Movement.Peoples.Count > 0 && DemographyCatalog.IsPrimary(ours.Tag, born.Movement.Peoples[0]),
                "it speaks for our own people");
            Check(born.Movement.Homeland.Contains(abroad.Id), "and claims the ground it was founded in");
            Check(born.Movement.Support.GetValueOrDefault(abroad.MapIndex) > 0f, "with a following on the first day");
            Check(born.Tag != host.Tag && born.Tag != ours.Tag, "under a tag of its own");
            Check(born.Name.Length > 0, "and a name of its own");
            Check(ours.PoliticalPoints < 40f, "founding it costs political credit");
            Check(c.Chronicle.Entries.Any(entry => (entry.Kind ?? "").StartsWith("proxy_founded", StringComparison.Ordinal)),
                "the founding is written down");
            Check(KinStatecraft.Refusal(c, ours, abroad, "found_proxy").Length > 0,
                "a second movement in the same region is refused, because the first is still there");
            CheckLocalMovement(c, ours, host, born, abroad, home);
            _ = beforeMovements;
        }

        // ---- and the refusals that keep it rare ---------------------------------------
        {
            var thin = Fixture(out var oursThin, out _, out var abroadThin, out _, ourShareAbroad: 0.2f, oursTreasury: 20f, ourPoliticalPoints: 40f);
            var few = KinStatecraft.Refusal(thin, oursThin, abroadThin, "found_proxy");
            Check(few.Length > 0 && few.Contains("Marches"), "too few of ours is refused, naming the region");

            var poor = Fixture(out var oursPoor, out _, out var abroadPoor, out _, ourShareAbroad: 0.5f, oursTreasury: 0.0001f, ourPoliticalPoints: 40f);
            Check(KinStatecraft.Refusal(poor, oursPoor, abroadPoor, "found_proxy").Length > 0,
                "and a treasury that cannot pay is refused");

            var unknown = Fixture(out var oursUnknown, out _, out var abroadUnknown, out _, ourShareAbroad: 0.5f, oursTreasury: 20f, ourPoliticalPoints: 0f);
            Check(KinStatecraft.Refusal(unknown, oursUnknown, abroadUnknown, "found_proxy").Length > 0,
                "and a government with no political credit cannot be seen doing it");
        }

        // ---- our offices inside somebody else's region --------------------------------
        {
            // Half the region ours, and a treasury that can pay to open the doors.
            var c = Fixture(out var ours, out var host, out var abroad, out _, ourShareAbroad: 0.5f,
                oursTreasury: 20f, ourPoliticalPoints: 40f);
            host.WeeklyTaxIncome = 10f;
            Check(KinStatecraft.Refusal(c, ours, abroad, "open_administration").Length == 0,
                "a quarter of the region and the money to open them is enough");
            Check(KinStatecraft.Do(c, ours, abroad, "open_administration"), "the offices open");
            Check(ParallelAdministration.Ours(c, ours, abroad), "and they are ours");
            Check(ours.PoliticalPoints < 40f, "opening them costs political credit");

            var beforeHost = host.Treasury;
            var beforeOurs = ours.Treasury;
            var beforeUnrest = abroad.Radicalism;
            ParallelAdministration.TickWeek(c);
            Check(host.Treasury < beforeHost, "the host no longer collects all of its tax here");
            Check(ours.Treasury > beforeOurs, "and what it loses, we take");
            Check(abroad.Radicalism > beforeUnrest, "the ground sours while nobody can see who is doing it");
            Check(abroad.AdministrationTaken > 0f, "and what has been taken is recorded for the panel");
            Check(ParallelAdministration.Describe(c, abroad).Length > 0, "the region can say who runs its paperwork");
            var fullUpkeep = ParallelAdministration.WeeklyUpkeep(c, ours, abroad);
            var fullTake = ParallelAdministration.WeeklyTake(c, host, abroad);
            abroad.AdministrationPopulationShare = .25f;
            Check(Math.Abs(ParallelAdministration.WeeklyUpkeep(c, ours, abroad) - fullUpkeep * .25f) < .000001f &&
                Math.Abs(ParallelAdministration.WeeklyTake(c, host, abroad) - fullTake * .25f) < .000001f,
                "local office upkeep and levy scale with covered residents rather than the whole reunited region");
            var limitedCash = host.Treasury;
            c.Defines.KinAdminDiscovery = 0;
            ParallelAdministration.TickWeek(c);
            Check(Math.Abs((limitedCash - host.Treasury) - (fullTake + fullUpkeep) * .25f) < .00001f,
                "the actual weekly office tick charges only its local share");

            Check(KinStatecraft.Refusal(c, ours, abroad, "open_administration").Length > 0,
                "a second administration in the same region is refused");
            Check(KinStatecraft.Do(c, ours, abroad, "close_administration"), "and ours can be closed");
            Check(!ParallelAdministration.Any(abroad), "after which the region is the host's paperwork again");
            Check(KinStatecraft.Refusal(c, ours, abroad, "close_administration").Length > 0,
                "with nothing left to close");
        }

        // ---- an office is a foothold for years, not a countdown for months -------------
        // Ten years of the bench opened sixteen offices and had sixteen of them found, because
        // the weekly chance was one constant. It now moves with two things a player can see:
        // how closely the host can watch, and how well our own people cover the paperwork.
        {
            var c = Fixture(out var ours, out var host, out var abroad, out _, ourShareAbroad: 0.5f,
                oursTreasury: 20f, ourPoliticalPoints: 40f);
            var (_, _, share) = KinStatecraft.Kin(c, ours, abroad);
            host.Stability = 0.9f;
            var watchful = ParallelAdministration.Watchfulness(c, host, share);
            host.Stability = 0.15f;
            var distracted = ParallelAdministration.Watchfulness(c, host, share);
            Check(watchful > distracted,
                "a stable host watches our offices more closely than one coming apart");
            Check(ParallelAdministration.Watchfulness(c, host, 0.85f) < ParallelAdministration.Watchfulness(c, host, 0.26f),
                "our offices hide better where our people are the region");

            host.Stability = 0.6f;
            var typical = ParallelAdministration.Watchfulness(c, host, 0.35f);
            Check(typical > 0f && 1f / typical > 80f,
                $"a typical office is expected to last years ({1f / typical / 52f:0.0} of them), not months");

            host.Stability = 0.2f;
            var durable = ParallelAdministration.Watchfulness(c, host, 0.8f);
            Check(durable > 0f && 1f / durable > 150f,
                $"and among our own majority under a collapsing host it lasts {(1f / durable) / 52f:0.0} years");

            var before = ParallelAdministration.Watchfulness(c, host, 0.3f);
            c.Defines.KinAdminDiscovery *= 2f;
            Check(Math.Abs(ParallelAdministration.Watchfulness(c, host, 0.3f) - before * 2f) < 1e-6f,
                "the configured base rate is the risk: doubling it in the defines doubles the chance");
            c.Defines.KinAdminDiscovery /= 2f;
        }

        // ---- being caught, and being shut ---------------------------------------------
        {
            var c = Fixture(out var ours, out var host, out var abroad, out _, ourShareAbroad: 0.5f,
                oursTreasury: 20f, ourPoliticalPoints: 40f);
            host.WeeklyTaxIncome = 10f;
            // Certain discovery and a host with the strength to act: the worst week it can have.
            c.Defines.KinAdminDiscovery = 1f;
            c.Defines.KinAdminShutdownChance = 1f;
            Check(KinStatecraft.Do(c, ours, abroad, "open_administration"), "the offices open in a hostile world");
            ParallelAdministration.TickWeek(c);
            Check(abroad.AdministrationExposed, "the host notices at once when it is certain to");
            Check(c.Chronicle.Entries.Any(entry => (entry.Kind ?? "") == "administration_exposed"),
                "and says so in public");
            // The same week's shutdown can follow exposure in the next week; one more week proves it.
            ParallelAdministration.TickWeek(c);
            Check(!ParallelAdministration.Any(abroad), "a strong host shuts them down");
            Check(c.Chronicle.Entries.Any(entry => (entry.Kind ?? "") == "administration_shut"),
                "and the shutting is written down");
        }

        // ---- the computer may found a movement, and that changes the list it is reading ----
        {
            // The crash a campaign reported on 24 July 2026: the AI walked `campaign.Nations`
            // while founding a movement, which adds a country to that list mid-enumeration.
            // The treasury has to clear the AI's own floor, which is measured in years of tax
            // income - a real country's, not a fixture's - so it is set to what that floor needs.
            var c = Fixture(out var ours, out var host, out var abroad, out _, ourShareAbroad: 0.5f,
                oursTreasury: 100f, ourPoliticalPoints: 40f);
            CampaignDiplomacy.Get(c, ours.Id, host.Id);           // a relation exists, at opinion 0
            c.Defines.AiKinOpinion = 100f;                        // ...which is bad enough for it
            c.Defines.AiKinProxyChance = 1f;                      // and the rarest act always pays
            // The fixture makes us the human player; the computer's look deliberately skips
            // a player's country, so hand this one to the computer for the test.
            ours.IsHuman = false;
            ours.IsPlayer = false;
            Check(KinStatecraft.ScanSummary(c).Contains("candidates=1"),
                "the month's scan finds our kin in somebody else's ground");
            var before = c.Nations.Count;
            var threw = false;
            try { KinStatecraft.Ai(c); }
            catch (InvalidOperationException) { threw = true; }
            Check(!threw, "the computer's own look does not modify the list it is walking");
            Check(c.Nations.Count == before + 1, "and it did found the movement it was considering");
            // One more pass over the live list, which would have thrown had it been left dirty.
            var movements = 0;
            foreach (var nation in c.Nations) if (nation.Movement is not null) movements++;
            Check(movements == 1, "leaving the world enumerable, with exactly one new movement in it");
            _ = abroad;
        }

        // ---- the same world twice makes the same decision ----------------------------
        {
            var first = Fixture(out var oursFirst, out _, out var abroadFirst, out _);
            var second = Fixture(out var oursSecond, out _, out var abroadSecond, out _);
            KinStatecraft.Do(first, oursFirst, abroadFirst, "agitate");
            KinStatecraft.Do(second, oursSecond, abroadSecond, "agitate");
            Check(Math.Abs(abroadFirst.Radicalism - abroadSecond.Radicalism) < 1e-6f,
                "the same seed and day leave the same unrest behind");
            Check(first.Chronicle.Entries.Count == second.Chronicle.Entries.Count,
                "and write the same number of lines");
            Check(first.Chronicle.Entries.Last().Kind == second.Chronicle.Entries.Last().Kind,
                "including whether the service noticed");
        }

        // ---- a mod can switch the whole thing off -----------------------------------
        {
            var c = Fixture(out var ours, out _, out var abroad, out _);
            c.FeatureOverrides["movements"] = false;
            var before = abroad.Radicalism;
            new KinStatecraftCommand { IssuerId = ours.Id, RegionMapIndex = abroad.MapIndex, Action = "agitate" }.Apply(c);
            Check(Math.Abs(abroad.Radicalism - before) < 1e-6f,
                "with the movements feature off, the command does nothing");
        }

        // ---- the discovery roll is a probability, not a sentence ----------------------
        // Six attempts in a bench year were all caught at a stated 22%, which has an expected
        // chance of one in ten thousand. The effect still applies on exposure, so a roll that
        // never lands reads as "always caught" rather than as a bug - and nobody notices.
        {
            const int samples = 40_000;
            var caughtLow = 0;
            var caughtHigh = 0;
            for (var i = 0; i < samples; i++)
            {
                // Inputs shaped like a real world: country ids into the hundreds, days into
                // decades, a few thousand regions.
                var roll = MovementRules.Roll(947986505, 1 + i % 327, i / 3, 1 + i % 1870);
                if (roll < 0.22f) caughtLow++;
                if (roll < 0.45f) caughtHigh++;
            }
            var low = caughtLow / (float)samples;
            var high = caughtHigh / (float)samples;
            Check(Math.Abs(low - 0.22f) < 0.01f, $"the 22% discovery roll catches about 22% of attempts ({low:P2})");
            Check(Math.Abs(high - 0.45f) < 0.01f, $"the 45% discovery roll catches about 45% of attempts ({high:P2})");
            Check(MovementRules.Roll(947986505, 12, 400, 7) == MovementRules.Roll(947986505, 12, 400, 7),
                "the same country, day and region roll the same number twice");
            var differing = 0;
            for (var day = 0; day < 200; day++)
                if (Math.Abs(MovementRules.Roll(947986505, 12, day, 7) - MovementRules.Roll(947986505, 12, day + 1, 7)) > 1e-6f)
                    differing++;
            Check(differing > 180, "consecutive days are not the same number");
        }

        // ---- the decision to act and the discovery roll are two different dice --------
        // The computer acts on a roll under its own chance (2-10 %) and Do decides exposure on
        // a roll under 15-45 %. One salt for both means the second die is never really thrown:
        // the operation that happened was already below every threshold. Ten years of the bench
        // recorded 26 agitations and 26 exposures before the two were split apart.
        {
            var c = Fixture(out var ours, out _, out var abroad, out _);
            var selectionSalt = abroad.MapIndex;
            Check(KinStatecraft.DiscoverySalt(abroad, "agitate") != selectionSalt,
                "discovery rolls on a different salt than the decision to act");
            var acted = 0;
            var caught = 0;
            for (var day = 0; day < 4000; day++)
            {
                if (MovementRules.Roll(c.Seed, ours.Id, day, selectionSalt) >= 0.10f) continue;
                acted++;
                if (MovementRules.Roll(c.Seed, ours.Id, day,
                        KinStatecraft.DiscoverySalt(abroad, "agitate")) < 0.22f) caught++;
            }
            Check(acted > 300, $"the computer would have acted on {acted} of 4000 days");
            var share = caught / (float)acted;
            Check(Math.Abs(share - 0.22f) < 0.05f,
                $"of the days it acted, about 22% are caught rather than all of them ({share:P1})");
        }
        }
        finally
        {
            MovementCatalog.ResetCatalog();
        }
    }
}
