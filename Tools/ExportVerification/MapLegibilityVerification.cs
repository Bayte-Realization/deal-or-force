using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using DealOrForce.Simulation;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyMapLegibility(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        game.VerificationPause();
        var world = game.VerificationWorld;
        world.AccessGate.EnterWrite();
        try { world.FinishStep(); world.ConfigureSinglePlayer(world.NationByTag("PSE").Id); }
        finally { world.AccessGate.ExitWrite(); }
        game.VerificationOrderObserver(false);
        CloseTourScreens(game);
        game.VerificationSelectPlayerCountry();
        var globe = game.VerificationGlobe;
        globe.CountryLabelsEnabled = true;
        game.VerificationRenderWeather = false;
        globe.FogOfWarActive = false;
        await Wait(.5);
        var before = CampaignFingerprint.Of(world);
        string[] names = { "DEU", "POL", "FRA", "UKR", "ROU", "ITA", "ESP", "TUR", "NLD", "SRB", "JPN", "AUS" };
        foreach (bool flat in new[] { false, true })
        {
            var projection = flat ? "flat" : "globe";
            var medium = new HashSet<string>();
            foreach (var distance in new[] { 9f, 16.5f, 24f })
            {
                game.VerificationContinuityView(flat, 47, 16, distance);
                await Wait(.85);
                var state = names.ToDictionary(tag => tag, tag => globe.VerificationLabelVisibility(world.NationByTag(tag).MapIndex));
                var visible = state.Where(p => p.Value.Visible).Select(p => p.Key).ToHashSet();
                GD.Print($"LABEL_RANGE {projection} {distance} " + string.Join(" ", state.Select(p =>
                    $"{p.Key}={p.Value.Cells}/{(p.Value.Visible ? 1 : 0)}")));
                if (distance == 9f)
                {
                    medium.UnionWith(visible);
                    Check(new[] { "DEU", "FRA", "POL", "UKR" }.All(medium.Contains),
                        $"{projection} European labels visible at regional zoom");
                }
                else
                {
                    var lost = medium.Except(visible);
                    Check(!lost.Any(), $"{projection} names retained at {distance}, lost {string.Join(", ", lost)}");
                }
                if (!flat) Check(!visible.Contains("AUS"), "the opposite hemisphere stays hidden");
                await Capture($"readability-{projection}-{(int)distance}");
            }
            game.VerificationContinuityView(flat, 31.7f, 37f, 5.55f);
            globe.FogOfWarActive = true;
            await Wait(.65);
            Check(globe.VerificationFogReady(world.Player.Id), $"{projection} visible and hidden provinces use the player mask");
            await Capture($"readability-{projection}-fog");
            globe.FogOfWarActive = false;
        }
        Check(before == CampaignFingerprint.Of(world), "changing projection, label range and fog does not mutate the simulation");
    }
}

public sealed partial class GlobePresentation
{
    internal (int Cells, bool Visible) VerificationLabelVisibility(int index)
    {
        var label = _countryLabels.FirstOrDefault(l => l.MapIndex == index);
        return (label.Cells, IsInstanceValid(label.Node) && label.Node.IsVisibleInTree() &&
            (!_mapLookAtlas || _countryAppliedAlpha.GetValueOrDefault(index) >= .15f));
    }

    internal bool VerificationFogReady(int player) => _hasUploadedVisionBytes && _uploadedVisionViewer == player &&
        _uploadedVisionBytes.Contains((byte)255) && _uploadedVisionBytes.Contains((byte)0);
}
