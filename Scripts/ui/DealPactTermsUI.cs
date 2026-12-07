using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// The deal composer's further terms (Ultimatum.DealPactTerms): in each half, a guarantee and a
/// recognised border among the strategic clauses, and a block for subjects - hand one over, let one
/// go, answer to the other side - each with its own picker. Written the way the composer family writes
/// a term with a named choice (the ultimatum's AddNationChoice): a checkbox, the refusal under it when
/// it is greyed out, and the picker below.
/// </summary>
public partial class DealOrForceGame
{
    // Keyed "give.subject_transfer", "ask.guarantee" and so on.
    private readonly Dictionary<string, CheckBox> _dealPactBoxes = new();
    private readonly Dictionary<string, OptionButton> _dealPactPicks = new();

    private static string DealPactHalf(bool ours) => ours ? "give" : "ask";

    private bool DealPactPressed(string half, string id) =>
        _dealPactBoxes.TryGetValue(half + "." + id, out var box) && IsInstanceValid(box) && box.ButtonPressed;

    private Variant DealPactPick(string half, string id) =>
        _dealPactPicks.TryGetValue(half + "." + id, out var pick) && IsInstanceValid(pick) && pick.ItemCount > 0 && pick.Selected >= 0
            ? pick.GetItemMetadata(pick.Selected) : default;

    /// <summary>The half as composed, with these terms read from its boxes and pickers.</summary>
    private Ultimatum.Side WithDealPactTerms(Ultimatum.Side side, bool ours)
    {
        var half = DealPactHalf(ours);
        var transfer = DealPactPressed(half, "subject_transfer");
        var release = DealPactPressed(half, "subject_release");
        var become = DealPactPressed(half, "become_subject");
        return side with
        {
            SubjectTransfer = transfer,
            SubjectTransferId = transfer ? DealPactPick(half, "subject_transfer").AsInt32() : 0,
            SubjectRelease = release,
            SubjectReleaseId = release ? DealPactPick(half, "subject_release").AsInt32() : 0,
            BecomeSubject = become,
            SubjectKind = become ? DealPactPick(half, "become_subject").AsString() : "",
            GuaranteeIndependence = DealPactPressed(half, "guarantee"),
            RenounceClaims = DealPactPressed(half, "renounce_claims")
        };
    }

    private void ClearDealPactTerms()
    {
        _dealPactBoxes.Clear();
        _dealPactPicks.Clear();
    }

    /// <summary>Remember a strategic clause box built by the half's own helper.</summary>
    private void KeepDealPactBox(bool ours, string id, CheckBox box) => _dealPactBoxes[DealPactHalf(ours) + "." + id] = box;

    /// <summary>The subjects block of one half: what its owner can do with its subjects, or with itself.</summary>
    private void BuildDealSubjectTerms(VBoxContainer half, Nation owner, Nation partner, bool ours)
    {
        half.AddChild(new HSeparator());
        half.AddChild(Title(Loc.Get("deal.section.subjects"), 13, Ui.Colour("text.accent")));
        var subjects = SubjectSystem.SubjectsOf(_campaign, owner).OrderBy(n => n.DisplayName, StringComparer.Ordinal).ToList();
        string NoSubjects() => subjects.Count == 0 && SubjectTransfers.Enabled(_campaign)
            ? Loc.Format("{0} has no subjects.", owner.DisplayName) : "";

        var transferable = subjects.Where(s => SubjectTransfers.TransferRefusal(_campaign, owner, partner, s.Id).Length == 0).ToList();
        var transferWhy = transferable.Count > 0 ? "" : NoSubjects() is { Length: > 0 } none ? none
            : SubjectTransfers.TransferRefusal(_campaign, owner, partner, subjects.FirstOrDefault()?.Id ?? -1);
        AddDealPactChoice(half, ours, "subject_transfer", "SubjectTransfer", transferWhy,
            transferable.Select(s => (s.DisplayName, Variant.From(s.Id))).ToList());

        var releasable = subjects.Where(s => SubjectTransfers.ReleaseRefusal(_campaign, owner, s.Id).Length == 0).ToList();
        var releaseWhy = releasable.Count > 0 ? "" : NoSubjects() is { Length: > 0 } nobody ? nobody
            : SubjectTransfers.ReleaseRefusal(_campaign, owner, subjects.FirstOrDefault()?.Id ?? -1);
        AddDealPactChoice(half, ours, "subject_release", "SubjectRelease", releaseWhy,
            releasable.Select(s => (s.DisplayName, Variant.From(s.Id))).ToList());

        var kinds = SubjectTransfers.VoluntaryKinds(_campaign);
        var becomeWhy = SubjectTransfers.BecomeRefusal(_campaign, owner, partner, kinds.FirstOrDefault() ?? "");
        AddDealPactChoice(half, ours, "become_subject", "BecomeSubject", becomeWhy,
            kinds.Select(k => (Tr(SubjectCatalog.Of(k)?.Name ?? k), Variant.From(k))).ToList());
    }

    /// <summary>One term with a named choice: the checkbox, its refusal when greyed out, and the picker.</summary>
    private void AddDealPactChoice(VBoxContainer half, bool ours, string id, string suffix, string refusal,
        IReadOnlyList<(string Text, Variant Meta)> choices)
    {
        var halfKey = DealPactHalf(ours);
        var box = new CheckBox
        {
            Name = (ours ? "DealGive" : "DealAsk") + suffix,
            Text = Loc.Get($"deal.{halfKey}.{id}"),
            Disabled = refusal.Length > 0,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            TooltipText = Ui.Tip(refusal.Length > 0 ? refusal : Loc.Get("deal.tip." + id))
        };
        half.AddChild(box);
        if (box.Disabled) half.AddChild(DealRefusal(refusal));
        box.Toggled += _ => RefreshDealComposer();
        _dealPactBoxes[halfKey + "." + id] = box;
        if (box.Disabled || choices.Count == 0) return;
        var pick = new OptionButton
        {
            Name = (ours ? "DealGivePick_" : "DealAskPick_") + id, FitToLongestItem = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 32)
        };
        for (var index = 0; index < choices.Count; index++)
        {
            pick.AddItem(choices[index].Text);
            pick.SetItemMetadata(index, choices[index].Meta);
        }
        pick.ItemSelected += _ => RefreshDealComposer();
        half.AddChild(pick);
        _dealPactPicks[halfKey + "." + id] = pick;
    }

    /// <summary>A counterproposal opens with these terms as the paper wrote them, on the swapped halves.</summary>
    private void LoadDealPactTerms(Ultimatum.Side side, bool give)
    {
        var half = DealPactHalf(give);
        void Box(string id, bool on)
        {
            // A greyed-out term stays unticked: the paper's term no longer stands, and the refusal under it says why.
            if (_dealPactBoxes.TryGetValue(half + "." + id, out var box) && IsInstanceValid(box))
                box.SetPressedNoSignal(on && !box.Disabled);
        }
        // Ticked only when the picker still offers what the paper named; never with another choice in its place.
        bool Pick(string id, Variant meta)
        {
            if (!_dealPactPicks.TryGetValue(half + "." + id, out var pick) || !IsInstanceValid(pick)) return false;
            for (var index = 0; index < pick.ItemCount; index++)
                if (pick.GetItemMetadata(index).Equals(meta)) { pick.Select(index); return true; }
            return false;
        }
        Box("subject_transfer", side.SubjectTransfer && Pick("subject_transfer", Variant.From(side.SubjectTransferId)));
        Box("subject_release", side.SubjectRelease && Pick("subject_release", Variant.From(side.SubjectReleaseId)));
        Box("become_subject", side.BecomeSubject && Pick("become_subject", Variant.From(side.SubjectKind ?? "")));
        Box("guarantee", side.GuaranteeIndependence);
        Box("renounce_claims", side.RenounceClaims);
    }
}
