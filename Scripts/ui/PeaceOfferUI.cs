using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Somebody has put a settlement to you.
///
/// The peace conference is the table you sit down at. This is the other direction, and it
/// did not exist: the AI's negotiation step began by checking whether the other side was a
/// person and giving up if it was, so a war involving a player could only ever end when the
/// player ended it. A country being beaten by a player fought to its last division without
/// once asking to stop, and a country beating a player took nothing and said nothing.
///
/// What arrives here is the same treaty that country would have signed with another AI,
/// with the border it is asking for drawn on the map behind this panel, so the decision is
/// made while looking at the thing being decided rather than at a number.
///
/// It arrives as a letter, not as a summons. The first version threw this window over the
/// whole screen the moment an offer existed and stopped the clock until it was answered, and
/// a player at war with a weaker neighbour had it in their face every few weeks - an
/// interruption no other piece of diplomacy makes, and one that made a war against the
/// computer feel like an argument with a door-to-door salesman. Now a new offer only sounds a
/// cue and shows up where every other incoming paper does: the alert on the strategic HUD,
/// the situation desk, the brief. The map keeps running. The full terms open here when the
/// player clicks one of those, and can be put down again unanswered ("Later"); an offer left
/// alone lapses on its own after the days it stands for (PeaceOffers).
/// </summary>
public partial class DealOrForceGame
{
    private Control _peaceOfferLayer = null!;
    private Label _peaceOfferTitle = null!;
    private Label _peaceOfferBody = null!;
    private ScrollContainer _peaceOfferScroll = null!;
    private Label _peaceOfferDeadline = null!;
    private Button _peaceOfferAccept = null!;
    private Button _peaceOfferRefuse = null!;
    private Button _peaceOfferLater = null!;
    private ulong? _incomingReviewedBorder;
    private ulong? _incomingLetter;
    private bool _waitingForPeaceReply;
    private int _shownPeaceOfferWar = -1;
    private int _shownPeaceOfferDay = -1;
    private (int Map, int Day, int Strategy, string Language) _shownPeaceOfferState;
    private IReadOnlyDictionary<int, int> _shownPeaceTransfers;

    /// <summary>The war whose terms the player asked to read, or -1 while the window is shut.</summary>
    private int _requestedPeaceOfferWar = -1;

    /// <summary>
    /// The offers already announced to this seat, as "war:day it was made", so the cue sounds
    /// once per letter and not on every refresh. A load or a change of seat primes this
    /// quietly, as the diplomatic inbox does: receiving the same paper again is not news.
    /// </summary>
    private HashSet<string> _peaceOfferNoticeKeys = new();
    private int _peaceOfferNoticeViewer = -1;

    private void BuildPeaceOfferInterface()
    {
        _peaceOfferLayer = FullLayer("PeaceOffer");
        _peaceOfferLayer.Visible = false;
        _peaceOfferLayer.MouseFilter = MouseFilterEnum.Stop;
        AddChild(_peaceOfferLayer);

        // No veil over the map. The border being asked for is drawn out there while this is
        // open, and dimming it would hide the only part of the offer that is not a sentence.
        var panel = TexturedPanel(_peaceOfferLayer, PanelSurface.Modal);
        Ui.Place(panel, "modal.peace_offer");
        var rows = PanelRows(panel, 22, 18, 8);

        var offerHead = ScreenHeader(rows, "Peace offer", "");
        _peaceOfferTitle = HeaderTitle(offerHead);
        BuildPeaceReviewStrip(rows);

        _peaceOfferScroll = new ScrollContainer { Name = "PeaceOfferScroll", SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto, MouseForcePassScrollEvents = false };
        rows.AddChild(_peaceOfferScroll);
        _peaceOfferBody = Title("", 15, Ui.Colour("text.body_soft"));
        _peaceOfferBody.Name = "PeaceOfferTerms";
        _peaceOfferBody.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _peaceOfferBody.AddThemeConstantOverride("line_spacing", 0);
        _peaceOfferBody.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _peaceOfferScroll.AddChild(_peaceOfferBody);

        _peaceOfferDeadline = Title("", 12, Ui.Colour("text.faint"));
        _peaceOfferDeadline.Name = "PeaceReviewStatus";
        _peaceOfferDeadline.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        rows.AddChild(_peaceOfferDeadline);

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 8);
        rows.AddChild(actions);
        _peaceOfferAccept = ActionButton("Sign it", () => AnswerPeaceOffer(true), 190, 46, true);
        _peaceOfferAccept.TooltipText = Ui.Tip(Tr("Accept the terms as written. The war ends today."));
        actions.AddChild(_peaceOfferAccept);
        _peaceOfferRefuse = ActionButton("Refuse", () => AnswerPeaceOffer(false), 190, 46);
        _peaceOfferRefuse.TooltipText = Ui.Tip(Tr("Send them away. The war goes on and they will not ask again for a while."));
        actions.AddChild(_peaceOfferRefuse);
        _peaceOfferLater = ActionButton("Later", ClosePeaceOffer, 190, 46);
        _peaceOfferLater.TooltipText = Ui.Tip(Tr("Put the terms down without answering. The offer waits in your alerts until it lapses."));
        actions.AddChild(_peaceOfferLater);
        foreach (var button in actions.GetChildren())
            if (button is Button choice) choice.SizeFlagsHorizontal = SizeFlags.ExpandFill;
    }

    /// <summary>
    /// Called on every interface refresh. Announces offers that have just arrived - a cue and
    /// a line in the feedback strip, nothing that takes the screen or the clock - and keeps the
    /// terms window, if the player opened it, showing an offer that still stands.
    /// </summary>
    private void RefreshPeaceOfferInterface()
    {
        if (_peaceOfferLayer is null) return;
        if (_campaign?.Player is null)
        {
            HidePeaceOffer();
            return;
        }

        var waiting = PeaceOffers.AwaitingAnswer(_campaign, _campaign.Player.Id);
        AnnounceNewPeaceOffers(waiting);

        if (_peaceReview is not null)
        {
            RefreshPeaceReview();
            return;
        }

        if (_requestedPeaceOfferWar < 0 || !_hudLayer.Visible || _peaceLayer is { Visible: true })
        {
            HidePeaceOffer();
            return;
        }

        // The letter the player opened may have been answered elsewhere or lapsed; fall back
        // to the next one only while the window is already open, never by opening it.
        var war = waiting.Find(candidate => candidate.Id == _requestedPeaceOfferWar);
        if (war is null)
        {
            if (waiting.Count == 0)
            {
                ClosePeaceOffer();
                return;
            }
            war = waiting[0];
            _requestedPeaceOfferWar = war.Id;
        }
        ShowPeaceOffer(war, waiting.Count);
    }

    /// <summary>
    /// Open the terms of one offer (or the oldest one waiting when no war is named), because
    /// the player clicked its alert, desk entry or brief line. This is the only way the window
    /// opens. It does not pause the game.
    /// </summary>
    internal void OpenPeaceOffer(int warId = -1)
    {
        if (_campaign?.Player is null) return;
        var waiting = PeaceOffers.AwaitingAnswer(_campaign, _campaign.Player.Id);
        if (waiting.Count == 0) return;
        if (_peaceReview is not null) ClosePeaceOffer();
        var war = warId >= 0 ? waiting.Find(candidate => candidate.Id == warId) : null;
        if (warId >= 0 && war is null) return;
        _requestedPeaceOfferWar = (war ?? waiting[0]).Id;
        _shownPeaceOfferWar = -1;
        RefreshPeaceOfferInterface();
    }

    private void AnnounceNewPeaceOffers(List<StrategicWar> waiting)
    {
        var keys = new HashSet<string>();
        foreach (var war in waiting) keys.Add($"{war.Id}:{war.PendingOfferDay}");
        var primed = _peaceOfferNoticeViewer == _campaign.Player.Id && !_observerMode;
        StrategicWar arrived = null;
        if (primed)
            foreach (var war in waiting)
                if (!_peaceOfferNoticeKeys.Contains($"{war.Id}:{war.PendingOfferDay}")) { arrived = war; break; }
        _peaceOfferNoticeKeys = keys;
        _peaceOfferNoticeViewer = _campaign.Player.Id;
        if (arrived is null) return;
        // The shared mailbox delivers one cue even when several papers arrive together.
        var proposer = _campaign.NationById(arrived.PendingOfferFromId);
        SetArmyFeedback(Simulation.Loc.Format("{0} has put peace terms to you. Open them from the alerts when you are ready.",
            proposer?.DisplayName ?? Tr("The other side")));
    }

    private void ShowPeaceOffer(StrategicWar war, int waitingCount)
    {
        var sameLetter = _peaceOfferLayer.Visible && _shownPeaceOfferWar == war.Id &&
            _shownPeaceOfferDay == war.PendingOfferDay;
        // A static front can still see a payment change or an army demobilise.
        var state = (_campaign.MapRevision, _campaign.ElapsedDays, _campaign.StrategicRevision, Loc.Language);
        bool unchanged = sameLetter && _shownPeaceOfferState == state;
        if (unchanged && _waitingForPeaceReply && IsNetworkClient) return;
        _peaceOfferDeadline.Text = PeaceOffers.Deadline(_campaign, war, waitingCount);
        if (unchanged && !_waitingForPeaceReply) return;

        var letter = CampaignFingerprint.OfPeaceLetter(war);
        sameLetter &= _incomingLetter == letter;
        var redraw = !sameLetter || _shownPeaceOfferState.Map != _campaign.MapRevision;
        _shownPeaceOfferState = state;
        _shownPeaceOfferWar = war.Id;
        _shownPeaceOfferDay = war.PendingOfferDay;
        _waitingForPeaceReply = false;
        _peaceOfferRefuse.Disabled = false;
        var transfers = ReadPeaceLetter(war, letter);
        if (redraw || ChangedPeaceColours(transfers)) DisplayPeaceColours(transfers);
        if (sameLetter) return;
        _peaceOfferScroll.ScrollVertical = 0;
        _peaceOfferLayer.Visible = true;
        _peaceOfferLayer.MoveToFront();
    }

    private IReadOnlyDictionary<int, int> ReadPeaceLetter(StrategicWar war, ulong letter)
    {
        PeaceOutcome outcome;
        ulong? signature;
        if (war.PendingOfferIsWritten)
        {
            outcome = war.PendingOffer is { IsSeparate: false } paper ? PeaceOutcome.Written(_campaign, war, paper) : null;
            signature = CampaignFingerprint.OfWrittenSignature(_campaign, war, letter, outcome);
        }
        else
        {
            var review = PeaceReview.Read(_campaign, war, war.PendingOfferFromId, war.PendingOfferTerms);
            outcome = review?.Outcome;
            signature = review?.Revision;
        }

        bool changed = _incomingLetter.HasValue && (_incomingLetter != letter || _incomingReviewedBorder != signature);
        _incomingLetter = letter;
        _incomingReviewedBorder = signature;
        if (!SetPeaceLetterText(war, outcome, changed)) return null;
        if (war.PendingOffer is not { IsSeparate: true, ReleaseRegions: false }) return outcome?.Transfers;

        return SeparatePeaceColours(war);
    }

    private IReadOnlyDictionary<int, int> SeparatePeaceColours(StrategicWar war)
    {
        var owners = new Dictionary<int, int>();
        foreach (var (province, receiverId) in SeparatePeace.Receivers(_campaign, war, war.PendingOffer))
            if (_campaign.NationById(receiverId) is { } receiver) owners[province] = receiver.MapIndex;
        return owners;
    }

    private bool SetPeaceLetterText(StrategicWar war, PeaceOutcome outcome, bool changed)
    {
        var block = PeaceOffers.SigningBlock(_campaign, war, _campaign.Player.Id);
        bool blocked = block.Length > 0;
        bool separate = war.PendingOffer is { IsSeparate: true };
        _peaceOfferTitle.Text = PeaceOffers.Title(_campaign, war);
        _peaceOfferAccept.Disabled = blocked;
        _peaceOfferAccept.TooltipText = Ui.Tip(blocked ? block : Tr(separate
            ? "peace_offer.sign_separate_tip" : "Accept the terms as written. The war ends today."));
        var body = PeaceLetterBody(war, outcome, block, changed);
        if (_peaceOfferBody.Text == body) return !blocked;
        _peaceOfferBody.Text = body;
        if (changed || blocked) _peaceOfferScroll.ScrollVertical = 0;
        return !blocked;
    }

    private string PeaceLetterBody(StrategicWar war, PeaceOutcome outcome, string block, bool changed)
    {
        // A separate treaty's description recalculates its recipients. Never display
        // a rejected replacement as the contents of the original letter.
        if (block.Length > 0 && war.PendingOffer is { IsSeparate: true }) return block;
        var body = PeaceOffers.DescribeForSigning(_campaign, war, outcome);
        if (block.Length > 0) return block + "\n\n" + body;
        return changed ? Tr("peace.review.changed") + "\n\n" + body : body;
    }

    private void DisplayPeaceColours(IReadOnlyDictionary<int, int> transfers)
    {
        _shownPeaceTransfers = transfers;
        if (transfers is { Count: > 0 }) _globe.SetPeacePreview(transfers);
        else _globe.ClearPeacePreview();
    }

    private bool ChangedPeaceColours(IReadOnlyDictionary<int, int> transfers)
    {
        if ((_shownPeaceTransfers?.Count ?? 0) != (transfers?.Count ?? 0)) return true;
        if (transfers is null) return false;
        foreach (var (province, recipient) in transfers)
            if (!_shownPeaceTransfers.TryGetValue(province, out var previous) || previous != recipient) return true;
        return false;
    }

    /// <summary>Put the terms down unanswered. The offer stays in the alerts until it lapses.</summary>
    private void ClosePeaceOffer()
    {
        var restoreDraft = _peaceReview is not null && _peaceLayer is { Visible: true } && _peaceDemand is not null;
        _requestedPeaceOfferWar = -1;
        HidePeaceOffer();
        if (restoreDraft) RefreshPeaceConference();
    }

    private void HidePeaceOffer()
    {
        if (_peaceOfferLayer is null || !_peaceOfferLayer.Visible) return;
        _peaceOfferLayer.Visible = false;
        if (_peaceReview is not null) ResetPeaceReview();
        _incomingReviewedBorder = _incomingLetter = null;
        _waitingForPeaceReply = false;
        _peaceOfferAccept.Disabled = _peaceOfferRefuse.Disabled = false;
        _shownPeaceOfferWar = -1;
        _shownPeaceTransfers = null;
        _globe.ClearPeacePreview();
    }

    private void AnswerPeaceOffer(bool accept)
    {
        if (_peaceReview is not null)
        {
            if (accept) ConfirmPeaceReview();
            return;
        }
        if (_campaign?.Player is null || _shownPeaceOfferWar < 0) return;
        if ((accept ? _peaceOfferAccept : _peaceOfferRefuse).Disabled) return;
        var warId = _shownPeaceOfferWar;
        CommitImmediateCampaignCommand(new AnswerPeaceOfferCommand
        {
            IssuerId = _campaign.Player.Id, WarId = warId, Accept = accept,
            ReviewedBorder = accept ? _incomingReviewedBorder : _incomingLetter
        }, refreshHud: false, wakeGlobe: true);

        var war = _campaign.Wars.Find(candidate => candidate.Id == warId);
        if (PeaceOffers.AwaitingAnswer(war, _campaign.Player.Id)) KeepPeaceLetterOpen(war);
        else FinishPeaceAnswer(war, accept);
        Refresh();
    }

    private void KeepPeaceLetterOpen(StrategicWar war)
    {
        // The client has submitted a command. Later still closes the letter
        // without refusing it while the answer is on the way to the host.
        if (!IsNetworkClient)
        {
            SetArmyFeedback(war.LastNegotiation);
            return;
        }
        _waitingForPeaceReply = true;
        _peaceOfferAccept.Disabled = _peaceOfferRefuse.Disabled = true;
        _peaceOfferDeadline.Text = Tr("Order sent to the host. Awaiting confirmation.");
    }

    private void FinishPeaceAnswer(StrategicWar war, bool accept)
    {
        ClosePeaceOffer();
        if (accept && war is { Ended: true }) SetArmyFeedback(war.PeaceSummary);
        else if (accept) SetArmyFeedback(!string.IsNullOrEmpty(war?.LastNegotiation)
            ? war.LastNegotiation
            : Tr("The offer could not be signed."));
        else SetArmyFeedback(Tr("The offer was refused. The war continues."));
    }
}
