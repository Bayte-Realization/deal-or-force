// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private PlayerLetter? _readRequest;
    private bool? _confirmRequest;
    private string _replyReceipt = "";

    // Attach once in deadline order. Keep sent and closed offers accessible
    // below the pending letters without moving controls through the scene tree.
    private sealed class MailRows
    {
        private readonly Dictionary<(LetterKind, int), Button> _rows = new();
        private Button _ordinary;

        internal void Add(LetterKind kind, int id, Button row, bool selected)
        {
            row.Alignment = HorizontalAlignment.Left;
            row.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.AccessibilityName = row.Text;
            if (IsTouchPrimaryUi)
            {
                row.CustomMinimumSize = new Vector2(0, DealAnswerTouch);
                row.AddThemeFontSizeOverride("font_size", Ui.Text(Ui.TypeStep(14)));
                FitDiplomacyButtonPlate(row, selected ? null : _ordinary);
                if (!selected) _ordinary ??= row;
            }
            _rows.Add((kind, id), row);
        }

        internal void Attach(VBoxContainer list, IReadOnlyList<PlayerLetter> pending)
        {
            foreach (var item in pending)
                if (_rows.Remove((item.Kind, item.Id), out var row)) list.AddChild(row);
            foreach (var row in _rows.Values) list.AddChild(row);
        }
    }

    private void ResetMailChoice()
    {
        _readRequest = null;
        _confirmRequest = null;
        _replyReceipt = "";
        _dealInboxMessage = "";
        _dealInboxSelected = _ultimatumInboxSelected = _assistanceInboxSelected = -1;
        _dealInboxConfirm = _ultimatumInboxConfirm = _assistanceConfirm = -1;
        ClearArmsInboxSelection();
    }

    private void ChooseMail(LetterKind kind, int id, PlayerLetter? item = null)
    {
        ResetMailChoice();
        switch (kind)
        {
            case LetterKind.Deal: _dealInboxSelected = id; break;
            case LetterKind.Demand: _ultimatumInboxSelected = id; break;
            case LetterKind.Assistance: _assistanceInboxSelected = id; break;
            case LetterKind.Shipment: _armsInboxSelected = id; break;
            default: _readRequest = item; break;
        }
    }

    private void ReadMail(LetterKind kind, int id, PlayerLetter? item = null)
    {
        if (!_dealInboxVisible || !IsInstanceValid(_dealInboxTerms)) return;
        ChooseMail(kind, id, item);
        _dealInboxTerms.ScrollVertical = 0;
        RefreshDealInbox(force: true);
    }

    private void AddDealRows(MailRows rows, DealOffer[] papers, Nation player)
    {
        foreach (var paper in papers)
        {
            var id = paper.Id;
            var incoming = paper.ToId == player.Id;
            var counterpart = _campaign.NationById(incoming ? paper.FromId : paper.ToId);
            var worth = DealWorthLine(paper);
            var state = Tr(OfferStateKey(paper));
            if (paper.ByRule) state = Loc.Format("{0} by rule", state);
            if (paper.Trade is { Renewal: true }) state = Loc.Format("Renewal · {0}", state);
            var pending = paper.Pending && incoming && paper.ExpiresDay > _campaign.ElapsedDays;
            var heading = pending
                ? Loc.Format("diplomacy.phone.incoming", counterpart?.DisplayName ?? "?", paper.ExpiresDay - _campaign.ElapsedDays)
                : Loc.Format("{0} · {1}", incoming ? Tr("Incoming") : Tr("Outgoing"), counterpart?.DisplayName ?? "?");
            var summary = worth.Length == 0 ? state : !pending || paper.ByRule || paper.Trade is { Renewal: true }
                ? state + "\n" + worth : worth;
            var current = id == _dealInboxSelected && _ultimatumInboxSelected < 0;
            var row = ActionButton(heading + "\n" + summary, () => ReadMail(LetterKind.Deal, id), 0, 54, current);
            row.Name = $"DiplomaticOffer_{id}";
            row.TooltipText = Loc.Format("Offer #{0}", id);
            rows.Add(LetterKind.Deal, id, row, current);
        }
    }

    private void AddDemandRows(MailRows rows, UltimatumPaper[] demands, Nation player)
    {
        foreach (var demand in demands)
        {
            var id = demand.Id;
            var incoming = demand.ToId == player.Id;
            var other = _campaign.NationById(incoming ? demand.FromId : demand.ToId);
            var title = incoming && demand.Pending && demand.ExpiresDay > _campaign.ElapsedDays
                ? Loc.Format("diplomacy.phone.demand", demand.ExpiresDay - _campaign.ElapsedDays) + "\n" + (other?.DisplayName ?? "?")
                : Loc.Format("Ultimatum · {0}\n{1}", other?.DisplayName ?? "?", Tr(UltimatumStateKey(demand)));
            var current = id == _ultimatumInboxSelected;
            var row = ActionButton(title, () => ReadMail(LetterKind.Demand, id), 0, 54, current);
            row.Name = $"Ultimatum_{id}";
            row.TooltipText = Loc.Format("Ultimatum #{0}", id);
            rows.Add(LetterKind.Demand, id, row, current);
        }
    }

    private void AddRequestRows(MailRows rows)
    {
        foreach (var item in _mailbox.Letters)
        {
            if (item.Kind is LetterKind.Demand or LetterKind.Deal or LetterKind.Shipment or LetterKind.Assistance) continue;
            bool selected = _readRequest == item;
            var title = RequestHeading(item);
            var sender = MailSender(item);
            if (item.Expires != int.MaxValue) title += " · " + MailTime(item.Expires);
            var row = ActionButton(title + "\n" + sender, () => ReadMail(item.Kind, item.Id, item), 0, 54, selected);
            row.Name = $"Letter_{item.Kind}_{item.Id}";
            row.TooltipText = Ui.Tip(row.Text);
            rows.Add(item.Kind, item.Id, row, selected);
        }
    }

    private string MailTime(int end) => Loc.Format("mail.remaining", System.Math.Max(0, end - _campaign.ElapsedDays));

    private void DrawInboxLetters(Nation player, int scroll)
    {
        var papers = _campaign.DealOffers.Where(o => o.FromId == player.Id || o.ToId == player.Id)
            .OrderBy(o => !o.Pending).ThenBy(o => o.Pending ? o.ExpiresDay : -o.Id).ToArray();
        var demands = _campaign.UltimatumPapers.Where(o => o.FromId == player.Id || o.ToId == player.Id)
            .OrderBy(o => !o.Pending).ThenBy(o => o.Pending ? o.ExpiresDay : -o.Id).ToArray();
        var demand = demands.FirstOrDefault(o => o.Id == _ultimatumInboxSelected);
        if (demand is null) _ultimatumInboxSelected = -1;
        if (_readRequest is { } prior && !_mailbox.Letters.Contains(prior))
        {
            ResetMailChoice();
            _replyReceipt = Tr("mail.closed");
        }
        var rows = new MailRows();
        AddDealRows(rows, papers, player);
        AddDemandRows(rows, demands, player);
        AddRequestRows(rows);
        var independent = _readRequest.HasValue || _replyReceipt.Length > 0;
        var showDetail = !independent && demand is null;
        var aid = AddAssistanceInboxRows(rows, showDetail && _armsInboxSelected < 0);
        var shipment = AddArmsInboxRows(rows, showDetail && !aid);
        rows.Attach(_dealInboxRows, _mailbox.Letters);
        if (_dealInboxRows.GetChildCount() == 0)
            _dealInboxRows.AddChild(WrappedUltimatumText(Tr("mail.empty"), 14));
        _dealInboxScroll.SetDeferred("scroll_vertical", scroll);
        if (_replyReceipt.Length > 0) ShowLetterReceipt();
        else if (_readRequest is { } request) ShowPlayerRequest(request);
        else if (demand is not null) ShowUltimatumPaper(demand);
        else if (!aid && !shipment) ShowSelectedOffer(papers, player);
        _dealInboxKey = DealInboxKey();
    }
}
