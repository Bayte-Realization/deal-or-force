using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    public bool ElectionsEnabled { get; set; } = true;
    public int ElectionHandoverDays { get; set; } = 30;
    public int ElectionPostponeDays { get; set; } = 180;
    public float ElectionPostponePoliticalCost { get; set; } = 20;
    public float ElectionSuspendPoliticalCost { get; set; } = 50;
    public float ElectionRefusePoliticalCost { get; set; } = 40;
    public float ElectionResumePoliticalCost { get; set; } = 10;
    public float ElectionControlAdvantage { get; set; } = .22f;
    public float ElectionTermFatigue { get; set; } = .035f;
    /// <summary>The most authoritarian creed (ideology authority) a democracy's winning opposition may govern with.</summary>
    public float ElectionMaximumAuthority { get; set; } = .60f;
    public float ElectionDisputeRadicalism { get; set; } = .08f;
}

public sealed class ElectionState
{
    public string Government = "";
    public float Control;
    public int Round;
    public int IncumbentTerms;
    public string IncumbentName = "";
    public int LastDay = -1;
    public float IncumbentVote;
    public string Result = "";
    public bool Suspended;
    public int LastPostponedRound = -1;
    public int TransferOnDay = -1;
    public string Winner = "";
    public string WinnerTrait = "";
    public int WinnerBirthYear;
    public int DisputedUntilDay = -1;
    public int LastControlReviewDay = -1;
    /// <summary>The party that won the election and takes office at the hand-over (step 6 of the parties design); "" otherwise.</summary>
    public string WinnerPartyId = "";
}

public sealed partial class Nation { public ElectionState Elections; }
public enum ElectionAction { AcceptResult, RefuseResult, Postpone, Suspend, Resume }

/// <summary>
/// Cause: constitutional term expires. Facts: public approval, institutional control,
/// fatigue and a reproducible contest. Consequence: renewal or a named successor; rejecting
/// a defeat damages legitimacy. Action: hand over, dispute, postpone once, suspend or resume.
/// Parliament elects the government; it never replaces a hereditary/lifetime head of state.
/// </summary>
public static partial class ElectoralPolitics
{
    private static Dictionary<string, float> _initial;
    public static void ResetCatalog() => _initial = null;
    public static bool Enabled(Campaign c) => c is not null && c.Defines.RulersEnabled &&
        c.Defines.ElectionsEnabled && c.FeatureEnabled("rulers") && c.FeatureEraOpen("elections");
    public static bool Eligible(Nation n)
    {
        if (n is null || n.Movement is not null) return false;
        var office = Rulers.OfficeOf(n);
        return office.TermDays > 0 && (office.Dual || !office.HereditaryState && !office.LifeState);
    }
    private static LeaderProfile Executive(Campaign c, Nation n) => Rulers.OfficeOf(n).Dual
        ? Rulers.HeadOfGovernment(c, n) : Rulers.HeadOfState(c, n);
    private static float InstitutionalBase(Nation n) => Math.Clamp(
        (PoliticsCore.GovernmentOf(n).Centralisation - .4f) * .7f +
        Math.Max(0, PoliticsCore.IdeologyOf(n).Authority) * .65f, 0, .95f);

    private static float InitialControl(Nation n)
    {
        if (n.ReleasedFromId >= 0 || n.SecededFromId >= 0 || !string.IsNullOrWhiteSpace(n.FormedNationId) ||
            n.StartGovernment.Length > 0 && n.StartGovernment != n.Government ||
            n.StartIdeology.Length > 0 && n.StartIdeology != n.Ideology) return InstitutionalBase(n);
        return InitialControlTable.TryGetValue(n.Tag ?? "", out var value) ? value : InstitutionalBase(n);
    }

    /// <summary>Tag to the share of power its executive opens with, from `common/elections`.</summary>
    public static IReadOnlyDictionary<string, float> InitialControlTable
    {
        get
        {
            EnsureInitial();
            return _initial;
        }
    }

    private static void EnsureInitial()
    {
        if (_initial is not null) return;
        _initial = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in GameDataLoader.DataDocuments("common", "elections"))
        using (doc)
            Merge(doc.RootElement);
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        EnsureInitial();
        if (root.ValueKind != JsonValueKind.Object) return;
        var rows = root.TryGetProperty("initial_control", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object
            ? wrapped
            : root;
        foreach (var row in rows.EnumerateObject())
        {
            if (row.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (GameDataLoader.IsRemoved(row.Value, $"common/elections:{row.Name}"))
            {
                _initial.Remove(row.Name);
                continue;
            }
            if (row.Value.ValueKind == JsonValueKind.Number && row.Value.TryGetSingle(out var v) && float.IsFinite(v))
                _initial[row.Name] = Math.Clamp(v, 0, 1);
        }
    }

    public static float Approval(Campaign c, Nation n)
    {
        var mood = PoliticalCohorts.Mood(c, n);
        return mood.Reviewed ? mood.Government : Math.Clamp(.32f + n.Stability * .3f + n.WarSupport * .15f - n.ShortageIndex * .2f, 0, 1);
    }

    public static void Tick(Campaign c)
    {
        if (!Enabled(c)) return;
        foreach (var n in c.Nations)
        {
            if (n.Movement is not null || n.Population <= 0 || c.Fallen.Contains(n.Id)) continue;
            if (!Eligible(n))
            {
                if (n.Elections is { } former && former.Government != n.Government)
                {
                    former.Government = n.Government; former.TransferOnDay = -1;
                    former.Winner = ""; former.WinnerPartyId = ""; former.Suspended = true; n.NextElectionDay = -1;
                    c.MarkStrategicChange();
                }
                continue;
            }
            var office = Rulers.OfficeOf(n); var e = n.Elections;
            if (e is null)
            {
                n.Elections = e = new ElectionState { Government = n.Government, Control = InitialControl(n) };
                var since = office.Dual ? n.HeadOfGovernmentSinceDay : n.HeadOfStateSinceDay;
                // An overdue legacy save gets one election, not decades of catch-up rolls.
                if (n.NextElectionDay < 0) n.NextElectionDay = Math.Max(c.ElapsedDays + 1, Math.Max(0, since) + office.TermDays);
            }
            if (e.Government != n.Government)
            {
                e.Government = n.Government; e.Control = InstitutionalBase(n); e.Suspended = false;
                e.TransferOnDay = -1; e.Winner = ""; e.WinnerPartyId = ""; e.IncumbentTerms = 0;
                n.NextElectionDay = c.ElapsedDays + Math.Max(1, office.TermDays);
            }
            if (c.ElapsedDays % 30 == 17 && e.LastControlReviewDay != c.ElapsedDays)
            {
                e.Control = Math.Clamp(e.Control + (InstitutionalBase(n) - e.Control) * .01f -
                    (Approval(c, n) < .35f ? .008f : 0), 0, 1);
                e.LastControlReviewDay = c.ElapsedDays;
            }
            if (e.TransferOnDay >= 0)
            {
                if (c.ElapsedDays >= e.TransferOnDay) Transfer(c, n);
                continue;
            }
            if (e.Suspended) continue;
            if (!n.IsHuman && n.NextElectionDay - c.ElapsedDays is >= 0 and <= 30 &&
                e.LastPostponedRound != e.Round && Warfare.OpenWars(c).Any(w => !w.Ended && w.Involves(n.Id) &&
                    (w.CivilConflict || (w.IsAttacking(n.Id) ? w.WarScore : -w.WarScore) < -30)))
                new ElectionCommand { IssuerId = n.Id, Action = ElectionAction.Postpone }.Apply(c);
            if (c.ElapsedDays >= n.NextElectionDay) Hold(c, n);
        }
    }

    private static void Hold(Campaign c, Nation n)
    {
        // A multi-party country votes for parties (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.4):
        // the same calendar, the same hand-over, the government and course from the seats. The
        // player's country too, unless the campaign keeps its politics its own (PoliticsStrikesPlayers).
        if (PartyPolitics.ElectsParties(c, n) && PartyPolitics.ElectionsGovern(c, n)) { HoldParties(c, n); return; }
        var e = n.Elections; var executive = Executive(c, n);
        if (e.IncumbentName != executive.Name) e.IncumbentTerms = 0;
        e.IncumbentName = executive.Name;
        var noise = (Escalation.Roll(c.Seed, n.Id, 0xE1EC, e.Round, c.ElapsedDays) - .5f) * .28f;
        e.IncumbentVote = Math.Clamp(.5f + (Approval(c, n) - .55f) * .6f +
            e.Control * c.Defines.ElectionControlAdvantage -
            Math.Min(8, e.IncumbentTerms) * c.Defines.ElectionTermFatigue * (1f - e.Control) + noise, .05f, .95f);
        e.Round++; e.LastDay = c.ElapsedDays;
        n.NextElectionDay = c.ElapsedDays + Math.Max(1, Rulers.OfficeOf(n).TermDays);
        if (e.IncumbentVote >= .5f)
        {
            e.IncumbentTerms++; e.Result = "Incumbent re-elected";
            c.Chronicle.Record(c, "election_renewed", n.Id, place: executive.Name);
        }
        else
        {
            var candidate = Rulers.CandidatePool(c, n, 4).FirstOrDefault(p => p.Name != executive.Name);
            e.Winner = candidate.Name ?? Rulers.NewOfficeName(c, n, e.Round + 3000, NewOffice.Candidate);
            e.WinnerTrait = candidate.TraitId ?? "reformer";
            e.WinnerBirthYear = candidate.BirthYear != 0 ? candidate.BirthYear : c.Date.Year - 45;
            e.TransferOnDay = c.ElapsedDays + Math.Clamp(c.Defines.ElectionHandoverDays, 1, 365);
            e.Result = "Opposition victory; handover pending";
            c.Chronicle.Record(c, "election_lost", n.Id, place: e.Winner);
            if (!n.IsHuman)
            {
                var defy = e.Control > .60f && Escalation.Roll(c.Seed, n.Id, 0xDEFA, e.Round, c.ElapsedDays) <
                    e.Control * (executive.TraitId is "iron_hand" or "hawk" or "ideologue" ? .8f : .4f);
                new ElectionCommand { IssuerId = n.Id, Action = defy ? ElectionAction.RefuseResult : ElectionAction.AcceptResult }.Apply(c);
            }
        }
        // The player's country that keeps its politics its own still elects a chamber: the seats
        // follow the vote, its government stays (the person changes as before).
        PartyPolitics.Vote(c, n, e.Control, out _);
        c.MarkStrategicChange();
    }

    /// <summary>
    /// An election from parties (I.3.4): the parties' votes and seats (PartyPolitics.Vote). If the
    /// ruling party still holds the most seats it governs on - the executive stays, the coalition and
    /// the course are put together again from the new seats; otherwise the winning party's candidate
    /// is named and takes office at the hand-over with its party (Transfer), unless the incumbent
    /// refuses the result. The incumbent's vote is the ruling party's share of the votes.
    /// </summary>
    private static void HoldParties(Campaign c, Nation n)
    {
        var e = n.Elections; var executive = Executive(c, n);
        if (e.IncumbentName != executive.Name) e.IncumbentTerms = 0;
        e.IncumbentName = executive.Name;
        var ruling = PartyPolitics.RulingOf(n);
        PoliticalCareers.Sync(c, n);
        var senior = PartyPolitics.Vote(c, n, e.Control, out var rulingVote);
        PoliticalCareers.Result(c, n, senior, ruling);
        e.IncumbentVote = rulingVote;
        e.Round++; e.LastDay = c.ElapsedDays;
        n.NextElectionDay = c.ElapsedDays + Math.Max(1, Rulers.OfficeOf(n).TermDays);
        if (n.Parties is { } parties) parties.SnapElectionDay = -1;
        if (senior is null || senior == ruling)
        {
            e.IncumbentTerms++; e.Result = "Incumbent re-elected"; e.WinnerPartyId = "";
            PartyPolitics.FormGovernment(c, n, ruling?.Id ?? "");
            c.Chronicle.Record(c, "election_renewed", n.Id, place: executive.Name);
        }
        else
        {
            PartyPolitics.Events[(int)PartyPolitics.PartyEvent.ElectionLost]++;
            if (!PoliticalCareers.Nominate(c, n, senior))
            {
                var candidate = Rulers.CandidatePool(c, n, 4).FirstOrDefault(p => p.Name != executive.Name);
                e.Winner = candidate.Name ?? Rulers.NewOfficeName(c, n, e.Round + 3000, NewOffice.Candidate);
                e.WinnerTrait = candidate.TraitId ?? "reformer";
                e.WinnerBirthYear = candidate.BirthYear != 0 ? candidate.BirthYear : c.Date.Year - 45;
            }
            e.WinnerPartyId = senior.Id;
            e.TransferOnDay = c.ElapsedDays + Math.Clamp(c.Defines.ElectionHandoverDays, 1, 365);
            e.Result = "Opposition victory; handover pending";
            c.Chronicle.Record(c, "election_lost", n.Id, place: e.Winner);
            if (!n.IsHuman)
            {
                var defy = e.Control > .60f && Escalation.Roll(c.Seed, n.Id, 0xDEFA, e.Round, c.ElapsedDays) <
                    e.Control * (executive.TraitId is "iron_hand" or "hawk" or "ideologue" ? .8f : .4f);
                new ElectionCommand { IssuerId = n.Id, Action = defy ? ElectionAction.RefuseResult : ElectionAction.AcceptResult }.Apply(c);
            }
        }
        c.MarkStrategicChange();
    }

    public static bool MayAct(Campaign c, Nation n, ElectionAction action, out float cost, out string why)
    {
        cost = 0; why = "";
        if (!Enabled(c) || !Eligible(n) || n.Elections is not { } e || c.Fallen.Contains(n.Id))
        { why = Loc.Get("No active electoral constitution."); return false; }
        if (!Enum.IsDefined(typeof(ElectionAction), action)) { why = Loc.Get("Unknown election action."); return false; }
        var pending = e.TransferOnDay >= 0 && e.Winner.Length > 0;
        if (action is ElectionAction.AcceptResult or ElectionAction.RefuseResult)
        {
            if (!pending) { why = Loc.Get("There is no defeated incumbent awaiting a handover."); return false; }
            if (action == ElectionAction.RefuseResult) cost = c.Defines.ElectionRefusePoliticalCost;
        }
        else
        {
            if (pending) { why = Loc.Get("Resolve the election result before changing the calendar."); return false; }
            if (action == ElectionAction.Resume ? !e.Suspended : e.Suspended)
            { why = Loc.Get("This election calendar action is not currently available."); return false; }
            if (action == ElectionAction.Postpone && e.LastPostponedRound == e.Round)
            { why = Loc.Get("This electoral term has already been postponed once."); return false; }
            cost = action switch { ElectionAction.Postpone => c.Defines.ElectionPostponePoliticalCost,
                ElectionAction.Suspend => c.Defines.ElectionSuspendPoliticalCost, _ => c.Defines.ElectionResumePoliticalCost };
        }
        if (!float.IsFinite(cost) || cost < 0 || !float.IsFinite(n.PoliticalPoints) || n.PoliticalPoints < cost)
        { why = Loc.Format("Requires {0:0.#} political points.", cost); return false; }
        return true;
    }

    public static void Act(Campaign c, Nation n, ElectionAction action)
    {
        if (!MayAct(c, n, action, out var cost, out _)) return;
        n.PoliticalPoints -= cost; var e = n.Elections;
        switch (action)
        {
            case ElectionAction.AcceptResult: Transfer(c, n); return;
            case ElectionAction.RefuseResult:
                PoliticalCareers.Refused(c, n);
                e.TransferOnDay = -1; e.Result = "Incumbent refused to leave"; e.WinnerPartyId = "";
                e.DisputedUntilDay = c.ElapsedDays + 730; e.Control = Math.Min(1, e.Control + .08f);
                Discontent(c, n, 1f); c.Chronicle.Record(c, "election_refused", n.Id, place: e.Winner);
                // The government voted out stays as it stands, a minority without a majority of the
                // new seats (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.3.4).
                PartyPolitics.OnResultRefused(c, n); break;
            case ElectionAction.Postpone:
                n.NextElectionDay = Math.Max(c.ElapsedDays + 1, n.NextElectionDay) + Math.Clamp(c.Defines.ElectionPostponeDays, 1, 365);
                e.LastPostponedRound = e.Round; e.Result = "Election postponed";
                Discontent(c, n, .25f); c.Chronicle.Record(c, "election_postponed", n.Id); break;
            case ElectionAction.Suspend:
                e.Suspended = true; e.Result = "Elections suspended"; e.Control = Math.Min(1, e.Control + .12f);
                Discontent(c, n, .75f); c.Chronicle.Record(c, "election_suspended", n.Id); break;
            case ElectionAction.Resume:
                e.Suspended = false; n.NextElectionDay = c.ElapsedDays + Math.Clamp(c.Defines.ElectionHandoverDays, 1, 365);
                e.Result = "Elections restored"; e.Control = Math.Max(0, e.Control - .1f);
                c.Chronicle.Record(c, "election_resumed", n.Id); break;
        }
        c.MarkStrategicChange();
    }

    private static void Discontent(Campaign c, Nation n, float strength)
    {
        n.Stability = Math.Clamp(n.Stability - .08f * strength, 0, 1);
        foreach (var s in c.StatesOf(n))
        {
            s.Radicalism = Math.Clamp(s.Radicalism + Math.Clamp(c.Defines.ElectionDisputeRadicalism, 0, 1) * strength, 0, 1);
            if (s.GovernmentApproval >= 0) s.GovernmentApproval = Math.Max(0, s.GovernmentApproval - .18f * strength);
        }
    }
    private static void Transfer(Campaign c, Nation n)
    {
        var e = n.Elections;
        if (e is null || e.TransferOnDay < 0 || e.Winner.Length == 0) return;
        bool cabinet = Rulers.OfficeOf(n).Dual;
        var handover = SuccessionBrief.Before(c, n, cabinet, "election_transfer");
        if (cabinet)
        {
            n.HeadOfGovernmentName = e.Winner; n.HeadOfGovernmentTrait = e.WinnerTrait;
            n.HeadOfGovernmentBirthYear = e.WinnerBirthYear; n.HeadOfGovernmentSinceDay = c.ElapsedDays;
        }
        else
        {
            n.HeadOfStateName = e.Winner; n.HeadOfStateTrait = e.WinnerTrait;
            n.HeadOfStateBirthYear = e.WinnerBirthYear; n.HeadOfStateSinceDay = c.ElapsedDays;
        }
        e.TransferOnDay = -1; e.IncumbentTerms = 0; e.IncumbentName = e.Winner;
        e.Result = "Peaceful transfer of power"; e.DisputedUntilDay = -1; e.Control = Math.Max(0, e.Control - .05f);
        n.RulerGeneration++;
        // The winner governs with its party (I.3.4): the government and course from the seats. With
        // the parties off, or no party named, the course turns as before the parties (Alternate).
        if (PartyPolitics.ElectsParties(c, n))
        {
            if (!string.IsNullOrEmpty(e.WinnerPartyId) && PartyPolitics.ElectionsGovern(c, n)) PartyPolitics.FormGovernment(c, n, e.WinnerPartyId);
        }
        else Alternate(c, n);
        PoliticalCareers.Sync(c, n);
        e.WinnerPartyId = "";
        NationalModifiers.Invalidate(n);
        handover?.Record(c, n, e.Winner);
        c.Chronicle.Record(c, "election_transfer", n.Id, place: e.Winner); c.MarkStrategicChange();
    }
}

public static partial class ElectoralPolitics
{
    /// <summary>
    /// The opposition that wins a democracy governs with its own creed. The person used to change
    /// and the governing ideology never did, so a democracy kept the agenda it had in 2024 for ever
    /// and the only drift was the one-way slide of coups and crises. The incoming government takes
    /// the creed most of the electorate now holds, other than the outgoing one's - and the mood
    /// leans away from whoever wrote the laws, so the pendulum swings back in its turn. No price in
    /// stability: this is what a democracy is for. The player's own country is left to the player
    /// only when the campaign option PoliticsStrikesPlayers is off. With elections from parties
    /// (step 6) this is not called: the course comes from the coalition's seats.
    /// A democracy is a form whose data says <c>"party_system": "multi"</c> (common/governments);
    /// the set of five it was until step 3 of the parties design is now that field's value.
    /// </summary>
    private static string DemocraticFallbackCreed(int index) => (((index % 5) + 5) % 5) switch
    {
        0 => "liberalism",
        1 => "conservatism",
        2 => "social_democracy",
        3 => "socialism",
        _ => "nationalism"
    };

    private static void Alternate(Campaign c, Nation n)
    {
        if (n.IsHuman && !c.Defines.PoliticsStrikesPlayers || PoliticsCore.GovernmentOf(n).PartySystem != PartySystemKind.Multi) return;
        foreach (var share in PoliticalMood.Shares(c, n))
        {
            if (share.Governing || string.Equals(share.Ideology, n.Ideology, StringComparison.OrdinalIgnoreCase)) continue;
            // A ballot carries a creed a democracy can hold; the hard-authoritarian ones come by
            // coup and crisis (GovernanceEvents), not by the next election.
            if (IdeologyCatalog.Of(share.Ideology) is { } creed && creed.Authority > c.Defines.ElectionMaximumAuthority) continue;
            if (PoliticsCore.Refusal(c, n, "", share.Ideology).Length > 0) continue;
            PoliticsCore.SetRegime(c, n, null, share.Ideology, RegimeCause.Election);
            n.PoliticsChangedDay = c.ElapsedDays;
            return;
        }
        var offset = Math.Abs((int)(Escalation.Roll(c.Seed, n.Id, 0xA17E, c.ElapsedDays, n.RulerGeneration) * 5)) % 5;
        for (var i = 0; i < 5; i++)
        {
            var candidate = DemocraticFallbackCreed(offset + i);
            if (string.Equals(candidate, n.Ideology, StringComparison.OrdinalIgnoreCase)) continue;
            if (IdeologyCatalog.Of(candidate) is { } creed && creed.Authority > c.Defines.ElectionMaximumAuthority) continue;
            if (PoliticsCore.Refusal(c, n, "", candidate).Length > 0) continue;
            PoliticsCore.SetRegime(c, n, null, candidate, RegimeCause.Election);
            n.PoliticsChangedDay = c.ElapsedDays;
            return;
        }
    }
}

public sealed class ElectionCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public ElectionAction Action { get; init; }
    public void Apply(Campaign c)
    {
        if (!MechanicFeatures.Allows(c, this)) return;
        ElectoralPolitics.Act(c, c.NationById(IssuerId), Action);
    }
}
