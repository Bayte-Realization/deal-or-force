using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private sealed partial class SourcePanel
    {
        private void RefreshBorders()
        {
            _save.Disabled = InBorders && (_borderBusy || _proposal is not null);
            _check.Disabled = false;
            if (!InBorders) return;
            _mapFormat.Disabled = _borderBusy;
            _targetFormat.Disabled = _borderBusy || _targetFormat.ItemCount == 0;
            _check.Text = Border(_proposal is null ? "apply" : "accept");
            _check.Disabled = _borderBusy || _borderMap is null || (_proposal is null && !PendingBorder);
            var active = _borderMap is not null && !_borderBusy;
            var editable = active && _selected > 0;
            _ownerFilter.Editable = _holderFilter.Editable = editable;
            _province.Editable = active;
            _centre.Disabled = !active;
            _ownerList.Disabled = !editable || _ownerList.ItemCount == 0;
            _holderFilter.Editable = editable && Selected(_ownerList) != "UNORG";
            _holderList.Disabled = !_holderFilter.Editable || _holderList.ItemCount == 0;
            _borderUndo.Disabled = !active || (!PendingBorder && !_draft.CanUndoBorder);
            _borderRedo.Disabled = !active || PendingBorder || !_draft.CanRedoBorder;
            _borderSource.Disabled = !active || (_borderMap.ManagedText is null && !PendingBorder);
            _copyBorders.Disabled = _borderSource.Disabled || _targetFormat.ItemCount == 0;
            _comparison.Text = editable ? Comparison() : Border("pick_land");
        }

        private string Comparison()
        {
            var next = Proposed();
            return Loc.Format("scenario.border.compare_fmt", _previous.Owner, next.Owner, _previous.Controller, next.Controller);
        }

        private bool ApplyBorder()
        {
            if (_borderBusy || _proposal is not null) return false;
            if (!PendingBorder) return true;
            if (!int.TryParse(_province.Text, out var id) || id != _selected)
            {
                _province.Text = _selected.ToString(Loc.Culture);
                Status(Border("pending"), true);
                return false;
            }
            try
            {
                var comparison = Comparison();
                _draft.EditBorder(_borderMap, _selected, _previous, Proposed());
                _previous = _borderMap.Read(_selected);
                _borderCanvas.InvalidateMap();
                RefreshDetails();
                ResetBorderChoices();
                _comparison.Text = comparison;
                return true;
            }
            catch (Exception ex) { BorderFailure(ex); return false; }
        }

        private void BorderStep(bool redo)
        {
            if (PendingBorder)
            {
                _province.Text = _selected.ToString(Loc.Culture);
                ResetBorderChoices();
                return;
            }
            try
            {
                var (map, province) = _draft.StepBorder(_borderMap, redo);
                _borderCanvas.InvalidateMap();
                RefreshDetails();
                if (map == _borderMap.MapId) ChooseProvince(province, true);
                else Refresh();
                Status(Loc.Format(redo ? "scenario.area.redone_fmt" : "scenario.area.undone_fmt", map + " · " + province));
            }
            catch (Exception ex) { BorderFailure(ex); }
        }

        private void OpenBorderFile()
        {
            if (!ApplyBorder() || _borderMap?.ManagedText is null) return;
            Switch(ScenarioHistorySource.Provinces, _borderMap.ManagedPath);
            Search(_selected + ";");
        }

        private async void PreviewTransfer()
        {
            if (!ApplyBorder()) return;
            try
            {
                var input = _draft.PrepareTransfer(_borderMap, Selected(_targetFormat), ActivePackages());
                _borderBusy = true;
                Refresh();
                Status(Border("preparing"));
                var proposal = await Task.Run(() => Draft.PreviewTransfer(input));
                if (!Live) return;
                _borderBusy = false;
                if (proposal.Changes.Length == 0) { Refresh(); Status(Border("same_map")); return; }
                _proposal = proposal;
                _reviewTitle.Text = Loc.Format("scenario.border.review_fmt", _mapFormat.Text, _targetFormat.Text,
                    proposal.Changes.Length);
                _reviewPath.Text = proposal.Target.ManagedPath;
                var text = new StringBuilder();
                foreach (var row in proposal.Changes)
                {
                    text.Append(row.Source).Append(" → ").Append(row.Province).Append("     ")
                        .Append(row.Before.Owner).Append(" / ").Append(row.Before.Controller).Append(" → ")
                        .Append(row.After.Owner).Append(" / ").Append(row.After.Controller);
                    if (row.Nearest) text.Append("   ·   ").Append(Border("nearest"));
                    text.AppendLine();
                }
                _changes.Text = text.ToString();
                _borderBody.Hide();
                _borderReview.Show();
                Refresh();
                Status(Border("review_note"));
            }
            catch (Exception ex) { BorderFailure(ex); }
        }

        private void EndReview(bool accept)
        {
            if (_proposal is null) return;
            try
            {
                if (accept) _draft.AcceptTransfer(_borderMap, _proposal);
                _proposal = null;
                _borderReview.Hide();
                _borderBody.Show();
                RefreshDetails();
                Refresh();
                if (accept) Status(Border("applied"));
            }
            catch (Exception ex) { BorderFailure(ex); }
        }
    }
}
