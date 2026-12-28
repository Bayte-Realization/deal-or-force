using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The region panel's "Land and troops" block (LandArrangements): who holds the region by
/// arrangement, and what the player may do about it - ask to lease it, end a lease, keep the
/// troops when a lease runs out, send troops in without a war, hold the vote, go home. The
/// steps that cannot be taken back ask for a second click, as a declaration of war does.
/// </summary>
public partial class DealOrForceGame
{
    private VBoxContainer _arrangementBox;
    private Label _arrangementStatus;
    private HFlowContainer _arrangementButtons;
    private Label _arrangementFeedback;
    private string _arrangementPending = "";
    private (int Region, int Contract, int Count) _arrangementShown = (-1, -1, 0);

    private void EnsureArrangementBox()
    {
        if (_arrangementBox is not null || _regionControls is null) return;
        _arrangementBox = new VBoxContainer { Visible = false };
        _arrangementBox.AddThemeConstantOverride("separation", 5);
        _regionControls.AddChild(_arrangementBox);
        _arrangementBox.AddChild(Title("LAND AND TROOPS", 12, Ui.Colour("text.caption")));
        _arrangementStatus = Title("", 12, Ui.Colour("text.bright"));
        _arrangementStatus.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _arrangementBox.AddChild(_arrangementStatus);
        _arrangementButtons = new HFlowContainer();
        _arrangementButtons.AddThemeConstantOverride("h_separation", 5);
        _arrangementButtons.AddThemeConstantOverride("v_separation", 5);
        _arrangementBox.AddChild(_arrangementButtons);
        _arrangementFeedback = Title("", 12, Ui.Colour("text.accent_dim"));
        _arrangementFeedback.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _arrangementBox.AddChild(_arrangementFeedback);
    }

    private void RefreshArrangementActions()
    {
        EnsureArrangementBox();
        if (_arrangementBox is null) return;
        ClearArrangementButtons();
        var player = _campaign?.Player;
        var region = _selectedState;
        if (player is null || region is null || _observerMode || !_campaign.FeatureEnabled("land_arrangements"))
        {
            _arrangementBox.Visible = false;
            ResetArrangementReview();
            return;
        }
        var menu = new LandActionMenu(_campaign, region);
        if (_arrangementShown != menu.Identity)
        {
            _arrangementShown = menu.Identity;
            ResetArrangementReview();
        }
        var options = menu.Options().ToList();
        if (region.NationMapIndex != player.MapIndex && region.HeldById == player.Id && HeldRegions.Administered(_campaign, region))
            options.Add(new("Hold a referendum", "held_referendum",
                Loc.Get("A vote on joining us in the region our troops hold, in the middle of the war. Its owner will not recognise it and the world will count it against us; the region becomes ours in law."),
                HeldRegions.ReferendumRefusal(_campaign, player, region)));
        var pending = options.FirstOrDefault(o => o.Confirm && menu.Key(o) == _arrangementPending);
        _arrangementStatus.Text = menu.ReviewText(pending);
        _arrangementStatus.Visible = _arrangementStatus.Text.Length > 0;
        if (pending is null)
        {
            _arrangementPending = "";
            foreach (var choice in options) AddArrangementButton(menu, choice, false);
        }
        else AddArrangementReview(menu, pending);
        _arrangementBox.Visible = _arrangementStatus.Visible || options.Count > 0;
        if (_arrangementBox.Visible) _regionControls.Visible = true;
    }

    private void ClearArrangementButtons()
    {
        foreach (var child in _arrangementButtons.GetChildren())
        {
            _arrangementButtons.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void ResetArrangementReview()
    {
        _arrangementPending = "";
        _arrangementFeedback.Text = "";
    }

    private void AddArrangementReview(LandActionMenu menu, LandActionMenu.Choice pending)
    {
        AddArrangementButton(menu, pending, true);
        var cancel = ActionButton("Cancel", () =>
        {
            ResetArrangementReview();
            RefreshArrangementActions();
        }, 0, ArrangementButtonHeight());
        cancel.Name = "CancelLandArrangement";
        _arrangementButtons.AddChild(cancel);
    }

    private int ArrangementButtonHeight() => CurrentWorkspaceAppearance.Touch
        ? Mathf.CeilToInt(44f / Mathf.Clamp(Ui.PixelScale(_arrangementBox), .5f, 1f)) : 36;

    private void AddArrangementButton(LandActionMenu menu, LandActionMenu.Choice item, bool pending)
    {
        var title = pending && item.ReviewLabel.Length > 0 ? item.ReviewLabel : item.Name;
        var button = ActionButton(title, () => IssueArrangement(menu, item), 0, ArrangementButtonHeight());
        button.Disabled = item.Refusal.Length > 0;
        button.TooltipText = Ui.Tip(item.Hint + (button.Disabled ? "\n\n" + item.Refusal : ""));
        if (pending)
        {
            button.Name = "ConfirmLandArrangement";
            button.Modulate = Ui.Colour("state.warning");
            _arrangementFeedback.Text = Loc.Get("lease.confirm_again");
        }
        _arrangementButtons.AddChild(button);
    }

    internal static async System.Threading.Tasks.Task RevealArrangementReview(Control host, System.Func<bool> pending)
    {
        // The name and terms can wrap after the button row is rebuilt. Reveal
        // its current instance once, without stealing later manual scrolling.
        if (!IsInstanceValid(host) || !host.IsInsideTree()) return;
        var tree = host.GetTree();
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (!IsInstanceValid(host) || !host.IsVisibleInTree() || !pending()) return;
        if (host.FindChild("ConfirmLandArrangement", true, false)?.GetParent() is not Control target) return;
        for (Node node = target.GetParent(); node is not null; node = node.GetParent())
            if (node is ScrollContainer scroll) { scroll.EnsureControlVisible(target); target = scroll; }
    }

    private void IssueArrangement(LandActionMenu menu, LandActionMenu.Choice item)
    {
        if (_campaign?.Player is null || _selectedState is null) return;
        var current = LandArrangementSystem.Covering(_campaign, _selectedState.MapIndex);
        if (menu.Identity != (_selectedState.MapIndex, current?.Id ?? -1, current?.Regions.Count ?? 0))
        {
            _arrangementPending = "";
            RefreshArrangementActions();
            _arrangementFeedback.Text = Tr("lease.changed");
            return;
        }
        if (item.Confirm && _arrangementPending != menu.Key(item))
        {
            var key = _arrangementPending = menu.Key(item);
            RefreshArrangementActions();
            _ = RevealArrangementReview(_arrangementBox, () => _arrangementPending == key);
            return;
        }
        _arrangementPending = "";
        var command = menu.Order(item);
        CommitImmediateCampaignCommand(command, refreshHud: true, wakeGlobe: true);
        if (command.Done && item.Action == "send_troops") PlayStrategicCue("war_declared");
        RefreshArrangementActions();
        _arrangementFeedback.Text = command.Result.Length > 0 ? command.Result : command.Done ? "✓" : "";
    }

    private void ShowDepartureNotice(PlayerLetter item)
    {
        var lease = LeaseNotices.Find(_campaign, _dealAnswerSeat, item);
        if (lease is null)
        {
            RequestLine(Tr("mail.changed"));
            return;
        }
        RequestLine(Loc.Format("lease.mail.deadline", LandArrangementSystem.DateOfDay(_campaign, item.Expires),
            item.Remaining(_campaign.ElapsedDays))).Name = "LeaseDepartureDate";
        RequestLine(LandArrangementSystem.RegionNames(_campaign, lease)).Name = "LeaseDepartureRegions";
        var region = _campaign.StateByMapIndex(lease.Regions[0]);
        var leave = Tr("lease.mail.return");
        var stay = Tr("Keep the troops there");
        if (_confirmRequest is null) RequestLine(Tr("lease.mail.default"));
        void Option(string caption, string action, string id)
        {
            var title = RequestLine(caption, 16);
            title.Name = id;
            title.LabelSettings.FontColor = Ui.Colour("text.accent");
            RequestLine(LandArrangementSystem.ExitPreview(_campaign, lease, action, region)).Name = id + "Effect";
        }
        if (_confirmRequest != false) Option(leave, "withdraw", "LeaseChoiceLeave");
        if (_confirmRequest != true) Option(stay, "stay", "LeaseChoiceStay");
        RequestChoices(item, leave, stay, confirmYes: true, confirmNo: true);
    }

    private void ShowLeaseRequest(PlayerLetter item, Nation asker)
    {
        var offer = _campaign.LeaseOffers.Find(o => o.Id == item.Id);
        if (offer is null) { RequestLine(Tr("mail.closed")); return; }
        var region = _campaign.StateByMapIndex(offer.Region);
        var purpose = Loc.Get("lease.purpose." + (offer.Purpose.Length > 0 ? offer.Purpose : "military_base"));
        RequestLine(Loc.Format(offer.Renewal ? "mail.lease.renew" : "mail.lease.terms",
            asker.DisplayName, region?.DisplayName ?? "?", purpose, offer.Years, Fmt.Money(offer.RentPerYear)));
        if (offer.Renewal)
        {
            var scope = LandArrangementSystem.AgreementScope(_campaign,
                _campaign.LandArrangements.Find(a => a.Id == offer.ArrangementId));
            if (scope.Length > 0) RequestLine(scope);
        }
        RequestChoices(item, Tr("Accept"), Tr("Refuse"), confirmYes: true);
    }
}
