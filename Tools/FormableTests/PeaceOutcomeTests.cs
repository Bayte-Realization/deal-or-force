using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class PeaceOutcomeTests
{
    private enum Treaty { White, Region, Split, Exchange, OfferOnly }

    private static void Check(bool condition, string note)
    {
        if (!condition) throw new InvalidOperationException("FAIL peace outcome " + note);
        Console.WriteLine("PASS peace outcome " + note);
    }

    [TestSuite("--peace-outcome-only", IncludeInDefaultRun = false,
        Description = "2024 Odesa occupation, white peace, region and province awards, allied swaps and save round trips.")]
    public static void Run()
    {
        var oldLanguage = Loc.Language;
        var root = Path.Combine(Path.GetTempPath(), "dof-peace-outcome-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var treaty in Enum.GetValues<Treaty>()) Exercise(treaty, root);
            ReplayCounteroffers(root);
        }
        finally
        {
            Loc.Language = oldLanguage;
            Directory.Delete(root, true);
        }
    }

    private static void Attach(Campaign campaign)
    {
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var reason))
            throw new InvalidOperationException("peace outcome map " + reason);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var water, out _))
            map.AttachHydrology(water);
        campaign.AttachProvinceTopology(map);
    }

    private static void ReplayCounteroffers(string root)
    {
        var c = Campaign.CreateBootstrap(20261226);
        Attach(c);
        var proposer = c.NationByTag("ROU");
        var other = c.NationByTag("UKR");
        c.ConfigureSinglePlayer(other.Id);
        var war = new StrategicWar
        {
            Id = 882627, AttackerId = proposer.Id, DefenderId = other.Id,
            StartedDay = c.ElapsedDays - 1000, WarScore = 16f,
            ClaimedStateMapIndex = c.States.Single(s => s.Id == "ua_51").MapIndex
        };
        c.Wars.Add(war);
        c.MarkWarsChanged();
        var paper = new PeaceDemand
        {
            WarId = war.Id, ProposerId = proposer.Id, OfferReparations = true, OfferTradeConcessions = true,
            OfferDemilitarise = true, OfferDropClaims = true, OfferLongTruce = true
        };
        var map = c.ProvinceMap;
        paper.OfferProvinces.Add(Enumerable.Range(1, map.ProvinceCount).First(p => !map.IsWater(p) &&
            map.ProvinceToNation[p] == proposer.MapIndex && map.ProvinceToState[p] != proposer.CapitalStateMapIndex));
        Check(PeaceOffers.Put(c, war, proposer, other, paper), "an AI sends the human a paid territorial concession");
        var pending = ReloadOffer(c, war, root, "pending_concessions");
        var loadedWar = pending.Wars.Single(w => w.Id == war.Id);
        Check(SameCounteroffer(paper, loadedWar.PendingOffer), "the pending concessions survive reload");
        Check(PeaceOffers.Answer(pending, loadedWar, other.Id, false), "a restored bilateral offer can be refused");
        var refused = ReloadOffer(pending, loadedWar, root, "refused_concessions");
        var recorded = refused.Wars.Single(w => w.Id == war.Id);
        Check(recorded.RefusedOfferWasWritten && SameCounteroffer(paper, recorded.RefusedOffer),
            "the refusal records the actual concessions after reload");
    }

    private static Campaign ReloadOffer(Campaign c, StrategicWar war, string root, string slot)
    {
        var before = CampaignFingerprint.Of(c);
        SaveSystem.Save(root, slot, c, "");
        var loaded = SaveSystem.Load(root, slot, "", c.ProvinceMap.ProvinceCount);
        Check(loaded.Success, slot + " loaded " + loaded.Warning);
        Attach(loaded.Campaign);
        Check(CampaignFingerprint.Of(loaded.Campaign) == before && loaded.Campaign.Wars.Any(w => w.Id == war.Id),
            slot + " restores the campaign fingerprint");
        return loaded.Campaign;
    }

    private static bool SameCounteroffer(PeaceDemand expected, PeaceDemand restored) =>
        restored is { OfferReparations: true, OfferTradeConcessions: true, OfferDemilitarise: true,
            OfferDropClaims: true, OfferLongTruce: true } && restored.OfferProvinces.SetEquals(expected.OfferProvinces);

    private static void VerifyPaintOrder(Campaign c, Nation proposer, Nation other, Nation ally)
    {
        var map = c.ProvinceMap;
        var pair = c.StatesOf(other).Select(s => PeaceConference.ProvincesOfState(map, s.MapIndex))
            .Where(land => land.Count > 2 && land.All(p => map.ProvinceToNation[p] == other.MapIndex))
            .GroupBy(land => land.Count).First(group => group.Count() >= 2)
            .OrderBy(land => land[0]).Take(2).ToArray();
        int low = pair[0][0], high = pair[1][0];
        var before = c.Defines.SeparatePeaceEnabled;
        c.Defines.SeparatePeaceEnabled = true;
        foreach (var mode in new[] { "written", "bilateral", "separate" })
        {
            bool separate = mode == "separate";
            var war = new StrategicWar { Id = 882624, AttackerId = proposer.Id, DefenderId = separate ? ally.Id : other.Id,
                WarScore = 100, StartedDay = c.ElapsedDays - 1000 };
            if (separate) war.DefenderAllies.Add(other.Id);
            c.Wars.Add(war);
            c.MarkWarsChanged();
            var brush = new PeaceDemand { WarId = war.Id, ProposerId = proposer.Id, OfferLongTruce = mode == "bilateral",
                SeparateMemberId = separate ? other.Id : -1 };
            var ascending = PeaceConference.CopyTerms(brush);
            brush.Provinces.UnionWith(new[] { high, low });
            ascending.Provinces.UnionWith(new[] { low, high });
            // Reproduce the old mismatch directly: without command ordering each click
            // sequence wins a different whole region, even though the set is identical.
            if (mode == "written")
            {
                var reverse = PeaceConference.Tidy(c, war, brush.Provinces, proposer.MapIndex);
                var ordered = PeaceConference.Tidy(c, war, WrittenPeaceCommand.From(brush).Provinces, proposer.MapIndex);
                Check(reverse.Contains(high) && !reverse.Contains(low) && ordered.Contains(low) && !ordered.Contains(high),
                    $"equal claims {low} and {high} expose the first-encounter tie in raw rounding");
                Check(PeaceConference.ProvincesForRounding(c, ally, brush).SequenceEqual(brush.Provinces),
                    "the computer still uses its own draft order");
            }
            var preview = PeaceConference.Round(c, war, brush);
            Check(preview.Provinces.SetEquals(pair[0]) &&
                preview.Provinces.SetEquals(PeaceConference.Round(c, war, ascending).Provinces) &&
                brush.Provinces.First() == high, mode + " preview agrees in both click orders without editing the brush");
            ICampaignCommand command = mode == "written" ? WrittenPeaceCommand.From(brush) : BilateralPeaceCommand.From(brush);
            command.Apply(c);
            Check(war.PendingOffer is not null && war.PendingOffer.Provinces.SetEquals(preview.Provinces),
                mode + " delivers the region shown by the preview, " + war.LastNegotiation);
            c.Wars.Remove(war);
            c.MarkWarsChanged();
        }
        c.Defines.SeparatePeaceEnabled = before;
    }

    private static void VerifyPresets(Campaign c, StrategicWar war, ScenarioState region)
    {
        var sender = c.NationById(war.AttackerId);
        var winner = c.NationById(war.DefenderId);
        var letter = new StrategicWar { Id = war.Id, AttackerId = sender.Id, DefenderId = winner.Id,
            PendingOfferFromId = sender.Id, ClaimedStateMapIndex = region.MapIndex };
        foreach (var (province, controller) in war.OriginalController) letter.OriginalController[province] = controller;
        var original = CampaignFingerprint.Of(c);
        var wasSet = c.FeatureOverrides.TryGetValue("land_arrangements", out var enabled);
        var regions = c.Defines.PeaceWholeRegions;
        string Read(PeaceTerms terms)
        {
            letter.PendingOfferTerms = terms;
            return PeaceOffers.DescribeForSigning(c, letter, PeaceOutcome.Incoming(c, letter));
        }
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var four = language == "english" ? "four-year" : "четыр";
            c.Defines.PeaceWholeRegions = true;
            Check(Read(PeaceTerms.WhitePeace).Contains(four) && Read(PeaceTerms.StatusQuo).Contains(four) &&
                Read(PeaceTerms.StatusQuo).Contains(Loc.Get("peace.outcome.status_region")),
                language + " stock white peace and status quo name the actual four-year truce");
            c.Defines.PeaceWholeRegions = false;
            Check(Read(PeaceTerms.StatusQuo).Contains(Loc.Get("peace.outcome.status_province")),
                language + " deadlock uses the campaign border mode");
            VerifyFieldVictoryLetter(c, letter);
            c.FeatureOverrides["land_arrangements"] = true;
            Check(Read(PeaceTerms.Ceasefire).Contains(Loc.Get("peace.outcome.freeze")) &&
                PeaceOutcome.Incoming(c, letter) is { Transfers.Count: 0 } frozen &&
                frozen.Changes.Count == war.OriginalController.Count &&
                frozen.Changes.All(p => p.Value.Kind == PeaceOutcome.Disposition.Frozen &&
                    p.Value.NewController == sender.MapIndex && p.Value.NewOwner == winner.MapIndex),
                language + " armistice forecasts frozen control without an ownership award");
            c.FeatureOverrides["land_arrangements"] = false;
            Check(Read(PeaceTerms.Ceasefire).Contains(Loc.Get("peace.outcome.ceasefire_return")) &&
                PeaceOutcome.Incoming(c, letter)?.Changes.Count == war.OriginalController.Count,
                language + " armistice without frozen lines previews restored control");
            var threshold = Loc.Format("peace.outcome.secured", c.Defines.OccupationSecureThreshold);
            Check(Read(PeaceTerms.EnforceWarGoal).Contains(region.DisplayName) &&
                Read(PeaceTerms.EnforceDemands).Contains(threshold) && Read(PeaceTerms.Capitulate).Contains(threshold) &&
                Read(PeaceTerms.Capitulate).Contains(Loc.Format("peace.outcome.surrender", sender.DisplayName, winner.DisplayName)),
                language + " objective, secured ground and the direction of capitulation are explicit");
        }
        c.Defines.PeaceWholeRegions = regions;
        if (wasSet) c.FeatureOverrides["land_arrangements"] = enabled;
        else c.FeatureOverrides.Remove("land_arrangements");
        Loc.Language = "english";
        Check(CampaignFingerprint.Of(c) == original, "reading preset outcomes never resolves the war");
    }

    private static void VerifyFieldVictoryLetter(Campaign c, StrategicWar letter)
    {
        var sender = letter.PendingOfferFromId;
        var expected = PeaceOutcome.WhitePeace(c, letter);
        letter.PendingOfferTerms = PeaceTerms.FieldVictory;
        foreach (var actor in new[] { letter.AttackerId, letter.DefenderId })
        {
            letter.PendingOfferFromId = actor;
            var before = CampaignFingerprint.Of(c);
            var result = PeaceOutcome.Incoming(c, letter);
            var body = PeaceOffers.DescribeForSigning(c, letter, result);
            var victor = Loc.Format("peace.offer.field_winner", c.NationById(actor).DisplayName);
            Check(body.Contains(PeaceNegotiation.Description(PeaceTerms.FieldVictory)) &&
                  !body.Contains("field_victory.") && !body.Contains("Ваша страна победит") && !body.Contains("Your country wins"),
                Loc.Language + " the recipient is never told they win by recognising the opposing victory");
            Check(result is { Transfers.Count: 0 } && result.Changes.Count == expected.Changes.Count &&
                  expected.Changes.All(p => result.Changes[p.Key] == p.Value) && body.Contains(victor) &&
                  !body.Contains("peace.offer.field_winner") && CampaignFingerprint.Of(c) == before,
                Loc.Language + " military victory names the proposer and restores every pre-war garrison on either side");
        }
        letter.PendingOfferFromId = sender;
    }

    private static void Exercise(Treaty treaty, string root)
    {
        Loc.Language = "english";
        var c = Campaign.CreateBootstrap(20261226);
        Attach(c);
        var map = c.ProvinceMap;
        var proposer = c.NationByTag("ROU");
        var other = c.NationByTag("UKR");
        var ally = c.NationByTag("MDA");
        c.ConfigureSinglePlayer(proposer.Id);
        other.IsHuman = true; // Exercise delivery and confirmation as well as the outgoing preview.
        c.Defines.PeaceWholeRegions = treaty != Treaty.Split;
        if (treaty == Treaty.Region) VerifyPaintOrder(c, proposer, other, ally);
        var region = c.States.Single(s => s.Id == "ua_51");
        var land = PeaceConference.ProvincesOfState(map, region.MapIndex);
        Check(land.Count > 1 && land.All(p => map.ProvinceToNation[p] == other.MapIndex),
            $"{treaty} starts with {land.Count} provinces in {region.DisplayName}");
        var mirror = treaty is Treaty.Split or Treaty.OfferOnly;
        var war = new StrategicWar
        {
            Id = 882623, AttackerId = mirror ? other.Id : proposer.Id, DefenderId = mirror ? proposer.Id : other.Id,
            StartedDay = c.ElapsedDays - 1000, WarScore = mirror ? -100 : 100, ClaimedStateMapIndex = region.MapIndex
        };
        if (treaty == Treaty.Exchange) war.AttackerAllies.Add(ally.Id);
        c.Wars.Add(war);
        c.MarkWarsChanged();
        // A pre-war garrison demonstrates why the former controller and the owner are separate.
        if (treaty == Treaty.White) c.SetProvinceController(land[0], (ushort)ally.MapIndex);
        foreach (var p in land)
        {
            war.OriginalController[p] = c.ProvinceController[p];
            c.SetProvinceController(p, (ushort)proposer.MapIndex);
        }
        if (treaty == Treaty.White) VerifyPresets(c, war, region);
        var draft = new PeaceDemand { WarId = war.Id, ProposerId = proposer.Id };
        if (treaty is Treaty.Region or Treaty.Split or Treaty.Exchange) draft.Provinces.Add(land[0]);
        if (treaty == Treaty.Exchange) draft.BeneficiaryId = ally.Id;
        if (treaty is Treaty.Exchange or Treaty.OfferOnly)
            draft.OfferProvinces.Add(Enumerable.Range(1, map.ProvinceCount).First(p => !map.IsWater(p) &&
                map.ProvinceToNation[p] == proposer.MapIndex && map.ProvinceToState[p] != proposer.CapitalStateMapIndex));

        var before = CampaignFingerprint.Of(c);
        var preview = treaty == Treaty.White ? PeaceOutcome.WhitePeace(c, war) :
            PeaceOutcome.Written(c, war, PeaceConference.Round(c, war, draft));
        int kept = treaty == Treaty.Region ? land.Count : treaty == Treaty.Split ? 1 : 0;
        var ceded = treaty == Treaty.Exchange ? land.Count : kept;
        var recipient = treaty == Treaty.Exchange ? ally : proposer;
        Check(preview.Changes.Count == land.Count + draft.OfferProvinces.Count &&
            preview.Transfers.Count == ceded + draft.OfferProvinces.Count &&
            land.Take(ceded).All(p => preview.Transfers[p] == recipient.MapIndex) &&
            land.Skip(ceded).All(p => preview.Changes[p].Kind == PeaceOutcome.Disposition.Return &&
                preview.Changes[p].NewController == war.OriginalController[p] && preview.Changes[p].NewOwner == other.MapIndex) &&
            draft.OfferProvinces.All(p => preview.Transfers[p] == other.MapIndex), treaty + " projects both directions");
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var text = preview.Describe(c, proposer, int.MaxValue, out var rows);
            Check(rows > 0 && text.Contains(region.DisplayName) && !text.Contains("peace.outcome.") &&
                text.Contains(Loc.Format("peace.outcome.held", land.Count, kept)) &&
                (treaty != Treaty.Split || text.Contains($"1/{land.Count}")) &&
                (treaty != Treaty.Exchange || text.Contains(ally.DisplayName)), treaty + " " + language + " " + text);
        }
        Loc.Language = "english";
        Check(CampaignFingerprint.Of(c) == before && !war.Ended, treaty + " preview changes no campaign data");

        if (treaty == Treaty.White)
            Check(PeaceOffers.Put(c, war, proposer, other, PeaceTerms.WhitePeace), "white peace delivered");
        else if (draft.HasOffers)
        {
            var command = BilateralPeaceCommand.From(draft);
            command.Apply(c);
            Check(command.Delivered, treaty + " delivered " + command.Note);
        }
        else
        {
            var command = WrittenPeaceCommand.From(draft);
            command.Apply(c);
            Check(command.Delivered, treaty + " delivered " + command.Note);
        }
        before = CampaignFingerprint.Of(c);
        var letter = PeaceOutcome.Incoming(c, war);
        var body = PeaceOffers.Describe(c, war);
        var signing = PeaceOffers.DescribeForSigning(c, war, letter);
        Check(letter is not null && letter.Changes.Count == preview.Changes.Count &&
            preview.Changes.All(pair => letter.Changes[pair.Key] == pair.Value) &&
            signing.StartsWith(Loc.Format("peace.outcome.held", land.Count, kept), StringComparison.Ordinal) &&
            (treaty != Treaty.White || signing.Contains(Loc.Format("peace.outcome.garrison", ally.DisplayName, other.DisplayName))) &&
            (treaty != Treaty.OfferOnly || !body.Contains(Loc.Get("peace_offer.prewar")) && body.Contains(other.DisplayName)) &&
            CampaignFingerprint.Of(c) == before, treaty + " incoming offer matches without signing");
        new AnswerPeaceOfferCommand { IssuerId = other.Id, WarId = war.Id, Accept = true }.Apply(c);
        Check(war.Ended, treaty + " signed " + war.LastNegotiation);
        void Verify(Campaign world, string stage)
        {
            Check(preview.Changes.All(pair => world.ProvinceMap.ProvinceToNation[pair.Key] == pair.Value.NewOwner &&
                    world.ProvinceController[pair.Key] == pair.Value.NewController) &&
                (treaty != Treaty.Split || land.Select(p => world.ProvinceMap.ProvinceToState[p]).Distinct().Count() >= 2),
                treaty + " owners, controllers and region boundaries match " + stage);
        }
        Verify(c, "on signature");
        SaveSystem.Save(root, "peace", c, "");
        var saved = SaveSystem.Load(root, "peace", "", map.ProvinceCount);
        Check(saved.Success, treaty + " loaded " + saved.Warning);
        Attach(saved.Campaign);
        Verify(saved.Campaign, "after reload");
        if (treaty == Treaty.White)
        {
            var deadlock = new StrategicWar { Id = 882625, AttackerId = proposer.Id, DefenderId = ally.Id,
                StartedDay = c.ElapsedDays - 1000 };
            c.Wars.Add(deadlock);
            c.MarkWarsChanged();
            PeaceNegotiation.Resolve(c, deadlock, proposer.Id, PeaceTerms.StatusQuo, requireAcceptance: false);
            var until = c.ElapsedDays + 4 * 365;
            Check(deadlock.Ended && CampaignDiplomacy.Peek(c, proposer.Id, ally.Id)?.TruceUntil == until &&
                CampaignDiplomacy.Peek(c, proposer.Id, other.Id)?.TruceUntil == until,
                "white peace and status quo both sign the four years named on the letter");
        }
    }
}
