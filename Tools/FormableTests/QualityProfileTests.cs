using System;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// The quality ladder, and the governor that walks it.
///
/// The report was a campaign at one and a half frames a second on a machine whose graphics
/// card had fallen off the bus, and the game had no answer to it: the authored picture, at
/// whatever rate the software rasteriser could manage. These checks are about the answer -
/// that the ladder is ordered, that a software adapter starts at the bottom, that a tier the
/// player chose by hand is never moved, and that sustained slow frames really do buy a cheaper
/// picture while a single hitch does not.
/// </summary>
static class QualityProfileTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("quality: " + label);
        Console.WriteLine("PASS quality: " + label);
    }

    public static void Run()
    {
        QualityProfiles.ResetCatalog();
        var ladder = QualityProfiles.Ladder;
        Check(ladder.Count >= 3, "the ladder is data, not a constant (" + ladder.Count + " tiers)");
        var ordered = true;
        for (var index = 1; index < ladder.Count; index++)
            if (ladder[index].RenderScale > ladder[index - 1].RenderScale + 0.0001f) ordered = false;
        Check(ordered, "a cheaper tier never draws more pixels than the one above it");
        Check(ladder[^1].RenderScale < ladder[0].RenderScale, "the last tier is cheaper than the first");

        var software = QualityProfiles.For("auto", "Microsoft Basic Render Driver", "forward_plus");
        Check(software.Id == ladder[^1].Id, "a software rasteriser starts at the bottom");
        var llvmpipe = QualityProfiles.For("auto", "llvmpipe (LLVM 17.0, 256 bits)", "gl_compatibility");
        Check(llvmpipe.Id == ladder[^1].Id, "and so does Mesa's software renderer");
        var nvidia = QualityProfiles.For("auto", "NVIDIA GeForce RTX 3060", "forward_plus");
        Check(nvidia.Id == ladder[0].Id, "a graphics card starts at the top");
        var chosen = QualityProfiles.For("low", "NVIDIA GeForce RTX 3060", "forward_plus");
        Check(chosen.Id == "low", "a tier the player chose wins over the adapter");

        var governor = new FrameRateGovernor(ladder[0], automatic: true, windowFrames: 12);
        QualityProfile step = null;
        for (var frame = 0; frame < 12 * 200 && step is null; frame++) step = governor.Sample(50, 45);
        Check(step is not null && step.Order > ladder[0].Order,
            "sustained fifty-millisecond frames buy a cheaper tier (now " + governor.Profile.Id + ")");

        QualityProfile back = null;
        for (var frame = 0; frame < 12 * 4000 && back is null; frame++) back = governor.Sample(5, 2);
        Check(back is not null, "and a machine that recovers is allowed back up");

        var manual = new FrameRateGovernor(ladder[0], automatic: false, windowFrames: 12);
        QualityProfile moved = null;
        for (var frame = 0; frame < 12 * 4000 && moved is null; frame++) moved = manual.Sample(90);
        Check(moved is null && manual.Profile.Id == ladder[0].Id, "a tier chosen by hand is never moved");

        // A card that is busy at an acceptable frame rate is left alone: stepping down for it
        // took an RTX 3060 from high to low and back all game, with the map's layers coming and going.
        var warm = new FrameRateGovernor(ladder[0], automatic: true, windowFrames: 12);
        QualityProfile cooler = null;
        for (var frame = 0; frame < 12 * 400 && cooler is null; frame++) cooler = warm.Sample(16.6, 14.0);
        Check(cooler is null && warm.Profile.Id == ladder[0].Id,
            "a busy card at a good frame rate keeps the picture (now " + warm.Profile.Id + ")");

        // And a real step down trades pixels and shadows only: the clouds, the fog's mist, the
        // ships and the city names stay on the map.
        var slow = new FrameRateGovernor(ladder[0], automatic: true, windowFrames: 12);
        QualityProfile cheaper = null;
        for (var frame = 0; frame < 12 * 400; frame++) cheaper = slow.Sample(50, 45) ?? cheaper;
        Check(cheaper is not null && slow.Profile.Order > ladder[0].Order && slow.Profile.Weather &&
              slow.Profile.TradeTraffic && slow.Profile.CityLabels,
            "an automatic step down keeps every layer of the map (now " + slow.Profile.Id + ")");

        // A driver with no GPU timer answers nought. Read as "the card is idle", that moved a phone at
        // seventeen frames a second UP a tier and left it unable to ever come down.
        var middle = ladder[1];
        var untimed = new FrameRateGovernor(middle, automatic: true, windowFrames: 12);
        QualityProfile raised = null;
        for (var frame = 0; frame < 12 * 200 && raised is null; frame++) raised = untimed.Sample(60.0, 0.0);
        Check(raised is not null && raised.Order > middle.Order,
            "sixty-millisecond frames with no GPU timer buy a cheaper tier, not a dearer one (now " + untimed.Profile.Id + ")");
        var untimedFast = new FrameRateGovernor(middle, automatic: true, windowFrames: 12);
        QualityProfile better = null;
        for (var frame = 0; frame < 12 * 4000 && better is null; frame++) better = untimedFast.Sample(8.0, 0.0);
        Check(better is not null && better.Order < middle.Order, "and fast frames with no GPU timer still earn a better one");

        var fast = new FrameRateGovernor(ladder[0], automatic: true, windowFrames: 12);
        QualityProfile blurred = null;
        for (var frame = 0; frame < 12 * 400 && blurred is null; frame++) blurred = fast.Sample(6.9, 5.5);
        Check(blurred is null, "a fast uncapped run asks for a frame limit, not a poorer picture");
    }
}
