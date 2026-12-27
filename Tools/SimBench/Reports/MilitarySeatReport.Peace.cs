using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal sealed partial class MilitarySeatReport
{
    private void SeekSettlement()
    {
        float score = _war.IsAttacking(_seat.Id) ? _war.WarScore : -_war.WarScore;
        if (_profile is not (Profile.Reserve or Profile.Mobilise) && score > 0 && Gained() > 0 &&
            Available(_game, _war, PeaceTerms.EnforceDemands))
            ClaimVictory(PeaceTerms.EnforceDemands, score);
        else if (FieldVictory.Read(_game, _war, _seat.Id).Ready && Available(_game, _war, PeaceTerms.FieldVictory))
            ClaimVictory(PeaceTerms.FieldVictory, score);
    }

    private bool Available(Campaign game, StrategicWar war, PeaceTerms terms) =>
        PeaceNegotiation.BlockReason(game, war, _seat.Id, terms).Length == 0 &&
        PeaceOffers.DeliveryBlockReason(game, war, game.NationById(_seat.Id), game.NationById(_other.Id)).Length == 0;

    private void ClaimVictory(PeaceTerms terms, float score)
    {
        var restored = RestoreCampaign();
        var copy = restored.Wars.Single(w => w.Id == _war.Id);
        if (!Available(restored, copy, terms) || copy.WarScore != _war.WarScore ||
            copy.BelligerentCount != _war.BelligerentCount ||
            !_game.ProvinceController.SequenceEqual(restored.ProvinceController) ||
            FieldVictory.Read(restored, copy, _seat.Id) != FieldVictory.Read(_game, _war, _seat.Id))
            throw new InvalidOperationException("The saved campaign lost its military settlement.");
        Console.WriteLine($"CLAIM terms={terms} day={_game.ElapsedDays} score={score:F2} held={Gained()} participants={_war.BelligerentCount}");
        Sign(_game, _war, terms);
        Sign(restored, copy, terms);
        if (_war.AnnexedProvinces != copy.AnnexedProvinces ||
            !_game.ProvinceMap.ProvinceToNation.SequenceEqual(restored.ProvinceMap.ProvinceToNation) ||
            !_game.ProvinceController.SequenceEqual(restored.ProvinceController))
            throw new InvalidOperationException("Replaying victory changed the settlement map.");
        _tested = true;
    }

    private Campaign RestoreCampaign()
    {
        var save = SaveSystem.ExportNetworkSnapshot(_game, "military-seat");
        var restore = SaveSystem.ImportNetworkSnapshot(save, "military-seat");
        if (!restore.Success) throw new InvalidOperationException(restore.Warning);
        if (!ScenarioWorldCheck.AttachMap(restore.Campaign, out var warning)) throw new InvalidOperationException(warning);
        return restore.Campaign;
    }

    private void Sign(Campaign game, StrategicWar war, PeaceTerms terms)
    {
        new ProposePeaceCommand { IssuerId = _seat.Id, WarId = war.Id, Terms = terms }.Apply(game);
        if (!war.Ended || war.WinnerId != _seat.Id)
            throw new InvalidOperationException("A legal military settlement did not credit the seat.");
    }
}
