using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    // One workspace in State Affairs. Reuse its dismissal, input shield and sizing in both shells.
    private PanelContainer _stateAffairsMainPanel, _careersPanel;
    private Control _careersFlag, _careersTabs, _careersList, _careersBody;
    private VBoxContainer _careersPeople, _careersDetails, _careersSearch;
    private ScrollContainer _careersScroll;
    private Button _careersCountryButton, _careersLeadersTab, _careersMandatesTab, _careersRegionsTab;
    private int _careersNation = -1, _careersPerson = -1;
    private enum CareersTab { Leaders, Mandates, Regions }
    private CareersTab _careersTab;
    private (Campaign World, int Day, int Player, bool Observer, bool Enabled, string Language)? _careersStamp;
    private readonly List<(int Id, Button Button)> _careerButtons = new();
    private Action<PoliticalLeaderView, float, string> _updateCareer;
    private PoliticalLeaderView _visibleCareer;
    private bool _careerMetrics, _careerVotes;
    private Label _mandateSummary, _careersHeading, _careersCountryName;
    private readonly List<(Button Action, Label Detail, Label Refusal, string Goal, int Source, int Day)> _mandateRows = new();
    private static int CareersButtonHeight => Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 48 : 40;

    // Intel and diplomatic access do not grant the seat's internal workspace.
    // A missing player during a seat handover is not itself an observer grant.
    private static bool CareersObserver(Campaign c, bool uiObserver) =>
        c is not null && (uiObserver || c.ObserverMode);

    internal static bool MayReadPoliticalCareers(Campaign c, bool uiObserver, int nationId) =>
        c is not null && nationId >= 0 && (CareersObserver(c, uiObserver) || c.Player?.Id == nationId);

    internal void OpenPoliticalCareers()
    {
        if (_campaign is null) return;
        var nation = CareersObserver(_campaign, _observerMode)
            ? ObserverUiRules.ResolveInspectedNation(_campaign, _observerWatched ?? _selectedNation, preferLanded: true)
            : _campaign.Player;
        if (nation is not null) OpenCareersFor(nation.Id);
    }

    private void OpenCareersFor(int nationId)
    {
        if (!MayReadPoliticalCareers(_campaign, _observerMode, nationId) || !_campaign.FeatureEnabled("politics")) return;
        if (_stateAffairsLayer is not { Visible: true }) OpenScreen("State Affairs");
        if (_stateAffairsLayer is not { Visible: true }) return;
        if (!IsInstanceValid(_careersPanel) || _careersPanel.GetParent() != _stateAffairsLayer) BuildPoliticalCareers();
        _stateAffairsMainPanel.Hide();
        _careersPanel.Show();
        // This panel is created after State Affairs was raised, so the first
        // workspace layout could only measure the parent, not the dossier.
        FitWorkspaceNavigationInset(_stateAffairsLayer);
        ResetCareersCountry(nationId);
        RefreshPoliticalCareers();
    }

    // Conceal the previous page synchronously, even if the worker has the
    // campaign read lock. A later refresh will populate only the new subject.
    private void ResetCareersCountry(int nationId)
    {
        _careersNation = nationId;
        _careersPerson = -1;
        _careersTab = CareersTab.Leaders;
        _careersStamp = null;
        _careersSearch.Hide();
        if (_careersSearch.GetChildCount() != 0) ClearChildren(_careersSearch);
        _careersCountryButton.Hide();
        _careersCountryButton.Disabled = true;
        _careersCountryName.Hide();
        _careersFlag.Hide();
        _careersTabs.Hide();
        _careersBody.Hide();
        _careersScroll.ScrollVertical = 0;
        _refreshEstates = null;
    }

    private void RefreshCareersAfterSeatChange()
    {
        if (_stateAffairsLayer is not { Visible: true } || !IsInstanceValid(_careersPanel) ||
            (!_careersPanel.Visible && _leaveRegionalPreview is null)) return;
        EndRegionalPreview();
        RefreshPoliticalCareers();
    }

    private void HidePoliticalCareers()
    {
        EndRegionalPreview();
        if (!IsInstanceValid(_careersPanel) || !_careersPanel.Visible) return;
        if (_regionalPoliticsPanel is not null)
        {
            _regionalPoliticsPanel.Close();
            _regionalPoliticsPanel = null;
            ClearChildren(_careersDetails);
        }
        _refreshEstates = null;
        _careersPanel.Hide();
        if (IsInstanceValid(_stateAffairsMainPanel)) _stateAffairsMainPanel.Show();
        _careersStamp = null;
    }

    private void BuildPoliticalCareers()
    {
        _careerButtons.Clear();
        _careersPanel = TexturedPanel(_stateAffairsLayer);
        _careersPanel.Name = "PoliticalCareersPanel";
        Ui.Place(_careersPanel, "modal.ledger");
        var rows = PanelRows(_careersPanel, 20, 14, 10);
        var head = new HBoxContainer { Name = "CareersHeader" };
        head.AddThemeConstantOverride("separation", 10);
        rows.AddChild(head);
        var back = ActionButton("Back", () =>
        {
            if (_careersSearch.Visible) { _careersSearch.Hide(); RedrawCareers(); return; }
            HidePoliticalCareers();
            RefreshStateAffairs();
        }, 0, CareersButtonHeight);
        back.Name = "CareersBack";
        head.AddChild(back);
        var title = _careersHeading = Title(EstateCouncil.Title(_campaign), 20, Ui.Colour("text.bright"));
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        head.AddChild(title);
        _careersFlag = FlagFrame(null, 26);
        _careersFlag.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        head.AddChild(_careersFlag);
        _careersCountryButton = CareersButton(head, "CareersCountry", "", ToggleCareersCountryPicker);
        _careersCountryName = CareersText(head, "", "text.bright", 17);
        _careersCountryName.Name = "CareersCountryName";
        _careersCountryName.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _careersCountryName.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        var close = ActionButton("×", CloseStateAffairs, 44, CareersButtonHeight);
        close.Name = "CareersClose";
        head.AddChild(close);
        _careersSearch = new VBoxContainer { Name = "CareersCountryPicker", Visible = false, SizeFlagsVertical = SizeFlags.ExpandFill };
        rows.AddChild(_careersSearch);

        var tabs = new HBoxContainer { Name = "CareersTabs" };
        _careersTabs = tabs;
        rows.AddChild(tabs);
        _careersLeadersTab = CareersButton(tabs, "CareersLeaders", "careers.leaders", () =>
        {
            _careersTab = CareersTab.Leaders;
            RedrawCareers();
        });
        _careersMandatesTab = CareersButton(tabs, "CareersMandates", PoliticalMandates.Title, () =>
        {
            _careersTab = CareersTab.Mandates;
            RedrawCareers();
        });
        _careersRegionsTab = CareersButton(tabs, "CareersRegions", "regional_ui.title", () =>
        {
            _careersTab = CareersTab.Regions;
            RedrawCareers();
        });

        var body = new HBoxContainer { Name = "CareersBody", SizeFlagsVertical = SizeFlags.ExpandFill };
        _careersBody = body;
        body.AddThemeConstantOverride("separation", 14);
        rows.AddChild(body);
        _careersPeople = CareersScroll(body, "CareersRoster", 0.36f, out var list);
        _careersList = list;
        _careersDetails = CareersScroll(body, "CareersDetails", 0.64f, out _careersScroll);
    }

    private static VBoxContainer CareersScroll(Container parent, string name, float ratio, out ScrollContainer scroll)
    {
        scroll = new ScrollContainer
        {
            Name = name + "Scroll", FollowFocus = true,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = ratio
        };
        var rows = new VBoxContainer { Name = name, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(rows);
        parent.AddChild(scroll);
        return rows;
    }

    private Button CareersButton(Container rows, string name, string label, Action click, bool primary = false)
    {
        var b = ActionButton(label, click, 0, CareersButtonHeight, primary);
        b.Name = name;
        b.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        b.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        rows.AddChild(b);
        return b;
    }

    private static Label CareersText(Container parent, string text, string colour = "text.body_soft", int size = 14)
    {
        var line = Title(text, size, Ui.Colour(colour));
        line.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        parent.AddChild(line);
        return line;
    }

    private static VBoxContainer CareersCard(Container parent, string tone = "text.accent_dim")
    {
        var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        card.AddThemeStyleboxOverride("panel", Ui.ChromeBox("surface.inset", .87f, tone, .48f,
            cornerRadius: 2, borderWidth: 1, padX: 14, padY: 10, leftBorderWidth: 3));
        var lines = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        lines.AddThemeConstantOverride("separation", 6);
        card.AddChild(lines);
        parent.AddChild(card);
        return lines;
    }

    private void RedrawCareers()
    {
        _careersStamp = null;
        if (!_careersSearch.Visible && _careersSearch.GetChildCount() != 0) ClearChildren(_careersSearch);
        _careersBody.Show();
        _careersScroll.ScrollVertical = 0;
        // Hide the previous profile until we own a read window, including on country switches.
        _careersList.Hide();
        _careersScroll.Hide();
        RefreshPoliticalCareers();
    }

    private void RefreshPoliticalCareers()
    {
        var c = _campaign;
        if (!_careersPanel.Visible) return;
        var observer = CareersObserver(c, _observerMode);
        if (c is null || (!observer && c.Player is null)) { HidePoliticalCareers(); return; }
        if ((_careersStamp is { } old && (old.World != c || old.Observer != observer)) ||
            (!observer && (_careersSearch.Visible || _careersNation != c.Player.Id)))
            ResetCareersCountry(c.Player?.Id ?? -1);
        if (_careersSearch.Visible) return;
        // Never block a running simulation while the player scrolls. A missed window
        // is retried by the next State Affairs refresh with the previous page intact.
        if (!c.TryEnterRead(_careersStamp is null ? 16 : 0, true)) return;
        try
        {
            var n = observer ? c.NationById(_careersNation) : c.Player;
            if (n is null || c.Fallen.Contains(n.Id)) n = observer
                ? ObserverUiRules.ResolveInspectedNation(c, _observerWatched, preferLanded: true) : c.Player;
            if (n is null || !MayReadPoliticalCareers(c, _observerMode, n.Id))
            { HidePoliticalCareers(); return; }
            var active = c.Date.Year >= 1986 && c.ScenarioId is not ("1619" or "1854") &&
                c.PoliticalRosters is { } rosters && rosters.TryGetValue(n.Id, out var roster) &&
                roster.People.Count > 0;
            var stamp = (c, c.ElapsedDays, c.Player?.Id ?? -1, observer, active, Loc.Language);
            if (_careersStamp == stamp && _careersNation == n.Id) return;
            var samePage = _careersStamp is { } previous && previous.World == c &&
                previous.Player == (c.Player?.Id ?? -1) && previous.Observer == observer &&
                previous.Enabled == active && previous.Language == Loc.Language && _careersNation == n.Id;
            _careersStamp = stamp;
            _careersNation = n.Id;
            _careersHeading.Text = Loc.Get(EstateCouncil.Title(c));
            _careersCountryButton.Text = observer ? n.DisplayName + "  ▾" : "";
            _careersCountryButton.Disabled = !observer;
            _careersCountryButton.Visible = observer;
            _careersCountryName.Text = observer ? "" : n.DisplayName;
            _careersCountryName.Visible = !observer;
            _careersFlag.Show();
            SetFlag(_careersFlag, n.Tag, 26);
            _careersBody.Show();
            _careersTabs.Visible = active;
            _careersList.Visible = active && _careersTab == CareersTab.Leaders;
            _careersScroll.Show();
            if (!samePage)
            {
                if (_regionalPoliticsPanel is not null)
                {
                    _regionalPoliticsPanel.Close();
                    _regionalPoliticsPanel = null;
                }
                _visibleCareer = null;
                _updateCareer = null;
                _mandateSummary = null;
                _mandateRows.Clear();
                ClearChildren(_careersDetails);
            }
            bool own = !observer && n.Id == c.Player?.Id && n.IsHuman;
            if (!active)
            {
                _careersTab = CareersTab.Leaders;
                ShowCurrentLeadership(c, n, observer, samePage);
                return;
            }
            var pending = own && RegionalPolitics.HasPendingAnswer(c, n);
            SetRegionalIndicator(_careersRegionsTab, "regional_ui.title", pending);
            if (own) SetRegionalIndicator(_stateCareersButton, EstateCouncil.Title(c), pending);
            if (!samePage)
            {
                _careersMandatesTab.Text = PoliticalMandates.Title;
                ApplyLedgerButtonState(_careersMandatesTab, _careersTab == CareersTab.Mandates);
                ApplyLedgerButtonState(_careersLeadersTab, _careersTab == CareersTab.Leaders);
                ApplyLedgerButtonState(_careersRegionsTab, _careersTab == CareersTab.Regions);
            }
            if (_careersTab == CareersTab.Regions)
            {
                _regionalPoliticsPanel ??= new RegionalPoliticsPanel(this, c, n, own);
                _regionalPoliticsPanel.Refresh();
            }
            else if (_careersTab == CareersTab.Mandates) ShowPoliticalMandates(c, n, own);
            else ShowPoliticalLeaders(c, n, observer);
        }
        finally { c.ExitRead(); }
    }

    private void RunCareersCommand(Campaign c, Nation n, ICampaignCommand command)
    {
        if (_campaign != c || c.Player?.Id != n.Id || !n.IsHuman || ObserverUiRules.IsObserving(c, _observerMode)) return;
        c.Commands.Enqueue(command);
        c.Commands.ApplyAll(c);
        if (_careersTab == CareersTab.Regions && _careersStamp is { } stamp)
        {
            // Read back the order and both indicators, retaining this page's filter and selection.
            _careersStamp = (stamp.World, -1, stamp.Player, stamp.Observer, stamp.Enabled, stamp.Language);
            RefreshPoliticalCareers();
        }
        else RedrawCareers();
        Refresh();
    }

    private void ShowPoliticalMandates(Campaign c, Nation n, bool own)
    {
        var choices = own ? PoliticalMandates.Choices(c, n) : Array.Empty<PoliticalMandateChoice>();
        var mandate = PoliticalCareers.Mandate(c, n);
        // A visiting reader sees the last recorded result, never instructions
        // to choose a new target for another country's cabinet.
        var summary = own || mandate is { Active: true }
            ? PoliticalMandates.Summary(c, n)
            : mandate is { LastOutcome: "kept" or "broken" or "interrupted" }
                ? Loc.Format("mandate." + mandate.LastOutcome, PoliticalMandates.GoalName(mandate.Goal))
                : Loc.Get("careers.no_history");
        summary += PoliticalMandates.ExampleSummary(c, n, own);
        bool sameRows = _mandateSummary is not null && choices.Count == _mandateRows.Count;
        for (int iRow = 0; sameRows && iRow < choices.Count; iRow++)
        {
            var shown = _mandateRows[iRow];
            var choice = choices[iRow];
            sameRows = shown.Goal == choice.Goal && shown.Source == choice.SourceId && shown.Day == choice.SourceDay;
        }
        if (sameRows)
        {
            _mandateSummary.Text = summary;
            for (var index = 0; index < choices.Count; index++)
            {
                var existing = _mandateRows[index];
                existing.Action.Text = choices[index].Label;
                existing.Action.Disabled = existing.Refusal.Visible = !string.IsNullOrWhiteSpace(choices[index].Refusal);
                existing.Refusal.Text = choices[index].Refusal;
                existing.Detail.Text = choices[index].Detail;
            }
            return;
        }
        _mandateRows.Clear();
        ClearChildren(_careersDetails);
        var info = CareersCard(_careersDetails);
        CareersText(info, PoliticalMandates.Title, "text.accent", 20);
        _mandateSummary = CareersText(info, summary);
        _mandateSummary.Name = "CareersMandateSummary";
        int i = 0;
        foreach (var choice in choices)
        {
            var option = CareersCard(_careersDetails);
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 14);
            option.AddChild(row);
            var button = CareersButton(row, "CareersAdopt" + i++, choice.Label, () =>
                RunCareersCommand(c, n, new AdoptPoliticalMandateCommand
                {
                    IssuerId = n.Id, Goal = choice.Goal, SourceId = choice.SourceId, SourceDay = choice.SourceDay
                }));
            button.Disabled = !string.IsNullOrWhiteSpace(choice.Refusal);
            var detail = CareersText(row, choice.Detail, "text.bright");
            detail.SizeFlagsStretchRatio = 2f;
            detail.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            var reason = CareersText(option, choice.Refusal, "state.warning");
            reason.Visible = button.Disabled;
            _mandateRows.Add((button, detail, reason, choice.Goal, choice.SourceId, choice.SourceDay));
        }
    }

    private void ShowPoliticalLeaders(Campaign c, Nation n, bool observer)
    {
        var leaders = PoliticalCareers.Leaders(c, n);
        if (leaders.Count == 0)
        {
            _careersList.Hide();
            if (_visibleCareer is null && _careersDetails.GetChildCount() != 0) return;
            _visibleCareer = null;
            _updateCareer = null;
            ClearChildren(_careersDetails);
            CareersText(CareersCard(_careersDetails), n.Movement is not null || n.Population <= 0
                ? "career.need_country" : "careers.await");
            return;
        }
        var selected = leaders.FirstOrDefault(p => p.PersonId == _careersPerson)
            ?? leaders.FirstOrDefault(p => p.Incumbent) ?? leaders[0];
        var selectionChanged = _careersPerson != selected.PersonId;
        _careersPerson = selected.PersonId;
        if (_careerButtons.Count != leaders.Count || !IsInstanceValid(_careerButtons[0].Button) ||
            !_careerButtons.Select(row => row.Id).SequenceEqual(leaders.Select(p => p.PersonId)))
        {
            ClearChildren(_careersPeople);
            _careerButtons.Clear();
        }
        int index = 0;
        foreach (var person in leaders)
        {
            string caption = Loc.Get(person.Name) + "\n" + (string.IsNullOrEmpty(person.PartyName) ? person.Role : person.PartyName);
            var active = person.PersonId == selected.PersonId;
            if (index < _careerButtons.Count)
            {
                var row = _careerButtons[index++].Button;
                if (row.Text != caption) row.Text = caption;
                if (selectionChanged || _visibleCareer is null) ApplyLedgerButtonState(row, active);
                continue;
            }
            var personId = person.PersonId;
            var button = CareersButton(_careersPeople, "CareersPerson" + personId, caption, () =>
            {
                _careersPerson = personId;
                RedrawCareers();
            }, active);
            _careerButtons.Add((personId, button));
            index++;
            button.Alignment = HorizontalAlignment.Left;
            button.CustomMinimumSize = new Vector2(0, Math.Max(58, CareersButtonHeight));
        }

        var party = PartyPolitics.PartiesOf(n).Find(x => x.Id == selected.PartyId);
        bool metrics = observer || party?.Status == PartyStatus.Legal || CampaignIntel.PlayerCanInspect(c, n.Id);
        bool votes = party?.Status == PartyStatus.Legal && party.Role != PartyRole.Wing && PartyPolitics.ElectsParties(c, n);
        float swing = votes ? (PoliticalCareers.VoteFactor(c, n, selected.PartyId) - 1f) * 100f : 0f;
        var standing = CareerPartyStanding(c, n, party, selected.Role, votes);
        // A new day usually changes only the counters. Preserve focus and scrolling.
        if (_visibleCareer is { } shown && shown.PersonId == selected.PersonId && shown.Name == selected.Name &&
            shown.PartyId == selected.PartyId && shown.PartyName == selected.PartyName &&
            shown.Trait == selected.Trait && shown.Role == selected.Role &&
            _careerMetrics == metrics && _careerVotes == votes && shown.History.SequenceEqual(selected.History))
        {
            _updateCareer(selected, swing, standing);
            return;
        }
        _visibleCareer = selected;
        _careerMetrics = metrics;
        _careerVotes = votes;
        ClearChildren(_careersDetails);
        var personCard = CareersCard(_careersDetails, "text.accent");
        var heading = new HBoxContainer();
        heading.AddThemeConstantOverride("separation", 14);
        personCard.AddChild(heading);
        var identity = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        identity.AddThemeConstantOverride("separation", 6);
        heading.AddChild(identity);
        AddCareerPortrait(heading, c, n, selected);
        CareersText(identity, Loc.Get(selected.Name), "text.bright", 24).Name = "CareersPersonName";
        var role = CareersText(identity, "", "text.accent", 16);
        CareersText(identity, selected.Trait);
        var record = CareersText(identity, "");
        Action<float> trust = null, support = null, cohesion = null;
        Label vote = null, partyRecord = null;
        if (!string.IsNullOrEmpty(selected.PartyId))
        {
            var header = new HBoxContainer();
            personCard.AddChild(header);
            if (party is not null)
            {
                var accent = Ui.Colour("text.accent");
                if (IdeologyCatalog.Of(party.Ideology)?.Colour is { Length: > 0 } colour)
                    accent = Color.FromString(colour, accent);
                header.AddChild(new ColorRect
                {
                    CustomMinimumSize = new Vector2(12, 12), Color = accent,
                    SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore
                });
            }
            CareersText(header, selected.PartyName, "text.bright", 17);
            partyRecord = CareersText(personCard, "", "text.body_soft");
            partyRecord.Name = "CareersPartyStanding";
            if (metrics)
            {
                var scores = new HBoxContainer();
                scores.AddThemeConstantOverride("separation", 14);
                personCard.AddChild(scores);
                trust = CareerMetric(scores, "careers.trust");
                support = CareerMetric(scores, "careers.support");
                cohesion = CareerMetric(scores, "careers.cohesion");
                if (votes)
                {
                    vote = CareersText(personCard, "", "state.info");
                    vote.Name = "CareersVoteFactor";
                }
            }
        }
        var history = CareersCard(_careersDetails);
        history.Name = "CareersHistory";
        CareersText(history, "careers.history", "text.accent", 18);
        if (selected.History is not { Length: > 0 }) CareersText(history, "careers.no_history");
        else foreach (var line in selected.History) CareersText(history, line);
        _updateCareer = (person, change, partyLine) =>
        {
            role.Text = person.Role + "  ·  " + Loc.Format("careers.age", person.Age);
            record.Text = Loc.Format("careers.service", person.Terms, person.DaysInOffice, person.Victories, person.Defeats);
            if (partyRecord is not null)
            {
                partyRecord.Text = partyLine;
                partyRecord.Visible = !string.IsNullOrEmpty(partyLine);
            }
            trust?.Invoke(person.Trust);
            support?.Invoke(person.Support);
            cohesion?.Invoke(person.Cohesion);
            if (vote is null) return;
            var hint = person.Incumbent && !observer && c.Player?.Id == n.Id &&
                c.Defines.PoliticalMandatesEnabled && c.FeatureEnabled("government_promises");
            vote.Text = Math.Abs(change) >= .05f
                ? Loc.Format("careers.vote", change.ToString("+0.#;-0.#;0", Loc.Culture) + "%")
                : hint ? Loc.Get("careers.earn_trust") : "";
            vote.Visible = vote.Text.Length > 0;
            vote.AddThemeColorOverride("font_color", Ui.Colour(change < 0 ? "state.warning" : "state.info"));
        };
        _updateCareer(selected, swing, standing);
    }

    private void AddCareerPortrait(Container parent, Campaign c, Nation n, PoliticalLeaderView selected)
    {
        // A party's former leader never inherits its current executive's photograph.
        if (c.PoliticalRosters is null || !c.PoliticalRosters.TryGetValue(n.Id, out var roster)) return;
        bool state = selected.PersonId == roster.StateId;
        if (!state && !selected.Incumbent) return;
        var ruler = state ? Rulers.HeadOfState(c, n) : Rulers.HeadOfGovernment(c, n);
        if (ruler.Name != selected.Name || ruler.Age != selected.Age || !ShellOrchestrator.HasRealLeaderPortrait(ruler)) return;
        var portrait = BuildLeaderPortraitBadge(ruler, n.Color, 84, 104);
        portrait.Name = "CareersPortrait";
        parent.AddChild(portrait);
    }

    private static string CareerPartyStanding(Campaign c, Nation n, Party party, string role, bool votes)
    {
        if (party is null) return "";
        var parts = new List<string>(4);
        if (IdeologyCatalog.Of(party.Ideology) is { } ideology) parts.Add(Loc.Get(ideology.Name));
        var status = Loc.Get(party switch
        {
            { Status: PartyStatus.Underground } => "shell.party_underground",
            { Status: PartyStatus.Banned } => "shell.party_banned",
            { Role: PartyRole.Ruling } => "shell.party_ruling",
            { Role: PartyRole.Partner } => "career.role.partner",
            { Role: PartyRole.Wing } => "career.role.wing",
            _ => "career.role.opposition"
        });
        if (role != status) parts.Add(status);
        if (votes && PartyPolitics.PartiesOf(n).Exists(p => p.Seats > 0))
            parts.Add(Loc.Format("Seats: {0}", Fmt.Percent(party.Seats)));
        if (ElectoralPolitics.Enabled(c) && ElectoralPolitics.Eligible(n) && n.Elections is { } election)
        {
            if (election.Suspended) parts.Add(Loc.Get("Elections suspended"));
            else if (n.NextElectionDay > c.ElapsedDays)
                parts.Add(Loc.Format("Next election in {0} day(s)", n.NextElectionDay - c.ElapsedDays));
        }
        return string.Join("  ·  ", parts);
    }

    private static Action<float> CareerMetric(Container parent, string caption)
    {
        var metric = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        parent.AddChild(metric);
        CareersText(metric, caption, "text.caption", 12);
        var figure = CareersText(metric, "", "text.bright", 18);
        var bar = new ProgressBar
        {
            MinValue = 0, MaxValue = 1, Step = .001, ShowPercentage = false,
            CustomMinimumSize = new Vector2(0, 5), MouseFilter = MouseFilterEnum.Ignore
        };
        bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = Ui.Colour("text.caption", .15f) });
        bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = Ui.Colour("text.accent") });
        metric.AddChild(bar);
        return value => { figure.Text = Fmt.Percent(value); bar.Value = value; };
    }

    // Only the query and its first few hits produce controls, even in a very large world.
    private void ToggleCareersCountryPicker()
    {
        var c = _campaign;
        if (!CareersObserver(c, _observerMode) || !_careersPanel.IsVisibleInTree() ||
            _careersStamp is not { Observer: true } view || view.World != c) return;
        if (_careersSearch.Visible) { _careersSearch.Hide(); RedrawCareers(); return; }
        if (!c.TryEnterRead(16, true)) return;
        List<(string Caption, int Id)> countries = new();
        try
        {
            foreach (var n in c.Nations)
                if (n.Population > 0 && n.Movement is null && !c.Fallen.Contains(n.Id))
                    countries.Add((n.DisplayName + "  ·  " + n.Tag, n.Id));
        }
        finally { c.ExitRead(); }
        countries.Sort((a, b) => string.Compare(a.Caption, b.Caption, StringComparison.CurrentCultureIgnoreCase));
        _careersTabs.Hide();
        _careersBody.Hide();
        ClearChildren(_careersSearch);
        _careersSearch.Show();
        var search = Placeholder(new LineEdit
        {
            Name = "CareersCountrySearch", ClearButtonEnabled = true, CustomMinimumSize = new Vector2(0, CareersButtonHeight)
        }, "Find a country or tag...");
        _careersSearch.AddChild(search);
        var hits = CareersScroll(_careersSearch, "CareersCountries", 1f, out var scroll);
        var pages = new HBoxContainer();
        _careersSearch.AddChild(pages);
        int page = 0;
        const int pageSize = 10;
        Button previous = null, next = null;
        Label count = null;
        previous = CareersButton(pages, "CareersPrevious", "‹", () => { page--; ListCountries(); });
        count = CareersText(pages, "");
        count.HorizontalAlignment = HorizontalAlignment.Center;
        count.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        next = CareersButton(pages, "CareersNext", "›", () => { page++; ListCountries(); });
        search.TextChanged += _ => { page = 0; ListCountries(); };
        ListCountries();
        if (Platform.PlatformProfile.Current?.IsTouchPrimary != true) search.GrabFocus();

        void ListCountries()
        {
            if (_campaign != c || !CareersObserver(c, _observerMode) || !_careersSearch.Visible) return;
            ClearChildren(hits);
            int matches = 0;
            var query = search.Text.Trim();
            foreach (var country in countries)
            {
                if (!country.Caption.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
                if (matches++ / pageSize != page) continue;
                CareersButton(hits, "CareersNation" + country.Id, country.Caption,
                    () =>
                    {
                        if (_campaign == c && CareersObserver(c, _observerMode) && _careersSearch.Visible)
                            OpenCareersFor(country.Id);
                    }, _careersNation == country.Id);
            }
            scroll.ScrollVertical = 0;
            previous.Disabled = page == 0;
            next.Disabled = matches <= pageSize * (page + 1);
            count.Text = matches == 0 ? "0" : $"{page * pageSize + 1}–{Math.Min(matches, pageSize * (page + 1))} / {matches}";
        }
    }
}
