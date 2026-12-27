using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal sealed partial class MilitarySeatReport
{
    private void SeekSettlement()
    {
        float score = _war.IsAttacking(_seat.Id) ? _war.WarScore : -_war.WarScore;
        if (RequireLand)
        {
            SeekTerritory(score);
            return;
        }
        if (_profile is not (Profile.Reserve or Profile.Mobilise) && score > 0 && Gained() > 0 &&
            Available(_game, _war, PeaceTerms.EnforceDemands))
            ClaimVictory(PeaceTerms.EnforceDemands, score);
        else if (FieldVictory.Read(_game, _war, _seat.Id).Ready && Available(_game, _war, PeaceTerms.FieldVictory))
            ClaimVictory(PeaceTerms.FieldVictory, score);
    }

    private int[] _awarded = Array.Empty<int>();

    // Measure the treaty itself. Do not count land obtained before signature,
    // or a different province captured during the follow-up period.
    private int[] AwardedBy(Campaign signed)
    {
        var before = _game.ProvinceMap.ProvinceToNation;
        var after = signed.ProvinceMap.ProvinceToNation;
        return Enumerable.Range(1, signed.ProvinceMap.ProvinceCount)
            .Where(p => _initialOwners[p] == _other.MapIndex && before[p] == _other.MapIndex &&
                after[p] == _seat.MapIndex && !signed.ProvinceMap.WaterByProvince[p]).ToArray();
    }

    private int _nextSettlementCheck;

    // Test a legal offer on a detached world first. A credited victory, a
    // garrison or a frozen occupation alone cannot pass this stricter audit.
    private void SeekTerritory(float score)
    {
        if (score <= 0 || _game.ElapsedDays < _nextSettlementCheck) return;
        if (!_war.OriginalController.Keys.Any(p => _initialOwners[p] == _other.MapIndex &&
            _game.ProvinceController[p] == _seat.MapIndex &&
            _game.ProvinceOccupation[p] >= _game.Defines.OccupationSecureThreshold)) return;
        _nextSettlementCheck = _game.ElapsedDays + 7;
        foreach (var terms in new[] { PeaceTerms.EnforceWarGoal, PeaceTerms.EnforceDemands })
        {
            if (!Available(_game, _war, terms)) continue;
            ClaimVictory(terms, score);
            if (_tested) return;
        }
    }

    private bool Available(Campaign game, StrategicWar war, PeaceTerms terms) =>
        PeaceNegotiation.BlockReason(game, war, _seat.Id, terms).Length == 0 &&
        PeaceOffers.DeliveryBlockReason(game, war, game.NationById(_seat.Id), game.NationById(_other.Id)).Length == 0;

    private void ClaimVictory(PeaceTerms terms, float score)
    {
        using var catalogs = new ScenarioCatalogScope();
        var restored = RestoreCampaign();
        var copy = restored.Wars.Single(w => w.Id == _war.Id);
        if (!Available(restored, copy, terms) || copy.WarScore != _war.WarScore ||
            copy.BelligerentCount != _war.BelligerentCount ||
            !_game.ProvinceController.SequenceEqual(restored.ProvinceController) ||
            FieldVictory.Read(restored, copy, _seat.Id) != FieldVictory.Read(_game, _war, _seat.Id))
            throw new InvalidOperationException("The saved campaign lost its military settlement.");
        var review = PeaceReview.Read(_game, _war, _seat.Id, terms);
        if (review is null || review.Revision != PeaceReview.Read(restored, copy, _seat.Id, terms)?.Revision)
            throw new InvalidOperationException("The forecast changed on reload.");
        Sign(restored, copy, review);
        VerifyPrediction(restored, copy, review);
        _awarded = AwardedBy(restored);
        if (RequireLand && (copy.AnnexedProvinces <= 0 || _awarded.Length == 0)) return;
        WriteEvidence();
        Console.WriteLine($"CLAIM terms={terms} day={_game.ElapsedDays} score={score:F2} held={Gained()} participants={_war.BelligerentCount}");
        Sign(_game, _war, review);
        if (_war.AnnexedProvinces != copy.AnnexedProvinces ||
            !_game.ProvinceMap.ProvinceToNation.SequenceEqual(restored.ProvinceMap.ProvinceToNation) ||
            !_game.ProvinceController.SequenceEqual(restored.ProvinceController))
            throw new InvalidOperationException("Replaying victory changed the settlement map.");
        _tested = true;
        catalogs.Commit();
    }

    private void WriteEvidence()
    {
        var field = FieldVictory.Read(_game, _war, _seat.Id);
        var sides = _game.Nations.Where(n => _war.Involves(n.Id))
            .Select(n => (_war.IsAttacking(n.Id) ? "+" : "-") + n.Tag);
        Console.WriteLine($"FIELD wins={field.Wins} fought={field.Fought} home={field.HomeWins} span={field.DaysHeld} " +
            $"own={field.OwnLosses:F1} enemy={field.EnemyLosses:F1} required={field.RequiredLosses:F1} " +
            $"ready={field.Ready} sides={string.Join(",", sides)} awarded={string.Join(",", _awarded)}");
    }

    private Campaign RestoreCampaign()
    {
        var save = SaveSystem.ExportNetworkSnapshot(_game, "military-seat");
        var restore = SaveSystem.ImportNetworkSnapshot(save, "military-seat");
        if (!restore.Success) throw new InvalidOperationException(restore.Warning);
        if (!ScenarioWorldCheck.AttachMap(restore.Campaign, out var warning)) throw new InvalidOperationException(warning);
        return restore.Campaign;
    }

    private void VerifyPrediction(Campaign signed, StrategicWar war, PeaceReview review)
    {
        if (review.Outcome.MinimumOnly || review.Victor != war.WinnerId ||
            review.Outcome.Transfers.Count != war.AnnexedProvinces)
            throw new InvalidOperationException("The treaty did not give the announced victory and territory.");
        for (int p = 1; p <= _game.ProvinceMap.ProvinceCount; p++)
        {
            bool changes = review.Outcome.Changes.TryGetValue(p, out var transfer);
            int title = changes ? transfer.NewOwner : _game.ProvinceMap.ProvinceToNation[p];
            int control = changes ? transfer.NewController : _game.ProvinceController[p];
            if (signed.ProvinceMap.ProvinceToNation[p] != title || signed.ProvinceController[p] != control)
                throw new InvalidOperationException($"Unexpected settlement in province {p}.");
        }
        var summary = review.CountFor(_seat);
        Console.WriteLine($"PREVIEW day={_game.ElapsedDays} terms={review.Terms} held={summary.Held} kept={summary.Kept} gained={summary.Gained} checked={_game.ProvinceMap.ProvinceCount}");
    }

    private void Sign(Campaign game, StrategicWar war, PeaceReview review)
    {
        new ProposePeaceCommand { IssuerId = _seat.Id, WarId = war.Id, Terms = review.Terms, ReviewedBorder = review.Revision }.Apply(game);
        if (!war.Ended || war.WinnerId != _seat.Id)
            throw new InvalidOperationException("A legal military settlement did not credit the seat.");
    }
}
