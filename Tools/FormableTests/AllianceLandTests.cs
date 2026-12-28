// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

internal static class AllianceLandTests
{
    [TestSuite("--alliance-land-only", IncludeInDefaultRun = false,
        Description = "Opening border fragments, explicit titles and territorial alliance ruptures.")]
    internal static void Run()
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 42);
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var map, out var error))
            throw new InvalidOperationException(error);
        c.AttachProvinceTopology(map);

        var a = c.NationByTag("SAU");
        var b = c.NationByTag("EGY");
        var piece = c.StatesOf(b).Single(s => s.ParentMapIndex > 0 &&
            TerritorialClaims.TitleOf(c, a, s) == TerritorialTitle.Homeland);
        Require(LostLands.HasClaimedLand(c, a, b) && LostLands.Weight(c, a, b) > 0f,
            "the initial title exists independently of alliance policy");
        CheckEvidence(c, a, b, piece);
        CheckReview(c, a, b, shouldBreak: false);
        Require(TerritorialClaims.TitleOf(c, a, piece) == TerritorialTitle.Homeland &&
                LostLands.HasClaimedLand(c, a, b), "the review keeps the title");

        // Copied claims can coexist with the homeland inherited from the parent.
        piece.Claims.Add(a.Tag.ToLowerInvariant());
        CheckReview(c, a, b, shouldBreak: true);
        piece.Claims.Clear();
        TerritorialClaims.Renounce(c, a, piece);
        Require(!LostLands.HasAllianceDispute(c, a, b), "renunciation still removes the title");
        OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, a.Id, b.Id), "took_our_land");
        CheckReview(c, a, b, shouldBreak: true);
    }

    private static void CheckEvidence(Campaign c, Nation a, Nation b, ScenarioState piece)
    {
        bool Dispute() => LostLands.HasAllianceDispute(c, a, b);
        bool Keeps(string from, string to) =>
            LostLands.HasAllianceDispute(c, c.NationByTag(from), c.NationByTag(to));

        var before = CampaignFingerprint.Of(c);
        Require(!Dispute(), "the map alone gives Tabuk no automatic rupture");
        Require(Keeps("HTI", "USA") && Keeps("ARG", "GBR") && Keeps("GRC", "CYP"),
            "small explicit island claims and the claim on Cyprus remain");
        Require(Keeps("IND", "PAK") && Keeps("PAK", "IND"), "two-way titles remain");
        Require(Keeps("AZE", "ARM") && Keeps("FIN", "RUS"), "structural disputes remain");
        Require(before == CampaignFingerprint.Of(c), "reading disputes changes no campaign state");

        piece.CoreTags.Add(a.Tag);
        Require(Dispute(), "explicit core");
        piece.CoreTags.Clear();
        c.Homelands[a.Id].Add(piece.MapIndex);
        Require(Dispute(), "the claimant held the exact piece");
        c.Homelands[a.Id].Remove(piece.MapIndex);
        piece.OwnerSinceDay = 1;
        Require(Dispute(), "a transfer after opening");
        piece.OwnerSinceDay = -1;
        piece.Buildings[BuildingKind.Port] = 1;
        Require(Dispute(), "a port can make a small piece consequential");
        piece.Buildings.Remove(BuildingKind.Port);
        c.Defines.BorderShapeIgnoresDrawnBorders = false;
        Require(Dispute(), "the scenario can make even its drawn borders contentious");
        c.Defines.BorderShapeIgnoresDrawnBorders = true;
        var tension = c.Defines.TensionFromLostLand;
        c.Defines.TensionFromLostLand = 0f;
        Require(Dispute(), "disabling land tension does not waive territorial disputes");
        c.Defines.TensionFromLostLand = tension;
        var people = piece.Population;
        piece.Population = 100_000;
        Require(Dispute(), "material loss of population");
        piece.Population = people;
        Require(!Dispute(), "a previous result must not persist after the evidence changes");
    }

    private static void CheckReview(Campaign c, Nation a, Nation b, bool shouldBreak)
    {
        var manual = CampaignDiplomacy.Get(c, a.Id, b.Id);
        manual.RivalShiftDay = -9999;
        manual.RivalShiftReason = "";
        manual.Stance = DiplomaticStance.Allied;
        manual.Opinion = 100;
        manual.AllianceSinceDay = 0;
        var native = NativeCause(c, manual);
        AllyRivalShift.Tick(c);
        var expected = shouldBreak ? NativeAllianceReview.Cause.Land : NativeAllianceReview.Cause.None;
        Require(!native.HasValue || native.Value == expected, $"native expected {expected}, got {native}");
        Require(shouldBreak
                ? manual.Stance == DiplomaticStance.Rival && manual.RivalShiftReason == AllyRivalShift.Land
                : manual.Stance == DiplomaticStance.Allied,
            $"managed expected {expected}, got {manual.Stance}/{manual.RivalShiftReason}");
        Console.WriteLine($"PASS alliance land expected={expected} native={native.HasValue}");
    }

    private static NativeAllianceReview.Cause? NativeCause(Campaign c, DiplomaticRelation pair)
    {
        var prior = (NativeAllianceReview.Enabled, NativeKernelsLoader.EnableOpinionReview,
            NativeKernelsLoader.EnableDiplomacyDefault);
        try
        {
            NativeAllianceReview.Enabled = NativeKernelsLoader.EnableOpinionReview = true;
            NativeKernelsLoader.EnableDiplomacyDefault = true;
            if (!NativeAllianceReview.Available)
            {
                Require(Environment.GetEnvironmentVariable("DOF_REQUIRE_NATIVE_KERNELS") != "1",
                    NativeKernelsLoader.Diagnostic);
                return null;
            }
            var kernel = new NativeAllianceReview();
            Require(kernel.PlanShifts(c, new List<DiplomaticRelation> { pair }) == 1, "one native decision");
            return kernel.ShiftAt(0).Cause;
        }
        finally
        {
            (NativeAllianceReview.Enabled, NativeKernelsLoader.EnableOpinionReview,
                NativeKernelsLoader.EnableDiplomacyDefault) = prior;
        }
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Alliance land: " + detail);
    }
}
