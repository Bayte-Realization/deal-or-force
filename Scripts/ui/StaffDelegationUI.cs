using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Everything a player can hand to their own staff, in one place (item 44).
///
/// All ministry controls share one submission path and read back the actual decision.
/// </summary>
public partial class DealOrForceGame
{
    internal static readonly (string Portfolio, string On, string Off, string Tooltip)[] StaffPortfolios =
    {
        (Delegation.Construction, "The works ministry plans construction", "Let the works ministry plan construction",
            "Selects and pays for regional projects using the same planner and fiscal reserve as other countries. Separate from tax and spending; taking it back does not cancel existing projects."),
        (Delegation.Research, "The research ministry selects technologies", "Let the research ministry select technologies",
            "The same weekly technology planner as other countries. Taking it back stops automatic selection, not progress on the current project. Unspent progress is retained."),
        (Delegation.Personnel, "The personnel office fills the cabinet", "Let the personnel office fill the cabinet",
            "Fills vacant ministerial portfolios on the same review and at the same appointment cost as other countries. Does not dismiss your appointees or decide elections."),
        (Delegation.Subjects, "The colonial office manages the subjects", "Let the colonial office manage the subjects",
            "Once a month it does what every other overlord's administration does: grants land to a fitting existing subject rather than founding micro-vassals, and releases an unruly, culturally foreign periphery as an autonomous satellite when the empire is overstretched. It never annexes, founds or dissolves a subject by choice, and never acts in wartime; those stay yours."),
        (Delegation.Budget, "The treasury is running itself", "Let the treasury run itself",
            "Hand tax and spending to the finance ministry. Once a month it sets every tax and every " +
            "spending line: the army by war, threat or peace; health, schools, roads and research towards " +
            "their norms while the month still closes; when money is short, the tax that costs least first, " +
            "and when there is money to give back, the most damaging tax first. It saves while the reserves " +
            "are thin and spends them down when they are past comfort. Every line it moves is listed under " +
            "the switch on the budget screen. It does not take decisions and does not touch the central bank. " +
            "Take it back whenever you like."),
        (Delegation.Industry, "The industry ministry runs production", "Let the industry ministry run production",
            "Hand the production screen to the industry ministry. Once a month it moves the conversion of civilian " +
            "industry to arms by war, threat or peace, and opens one priority line per pool for the good the country " +
            "is most short of, with only the units the other goods can spare. It also chooses production methods and " +
            "begins, pays for and joins megaprojects when reserves allow. What it leaves stays when you take it back."),
        (Delegation.Intelligence, "The secret service acts on its own", "Let the secret service act on its own",
            "Founds networks where the country most needs to know and runs operations through them, inside the same share of income " +
            "other services are held to. An operation that is found out is held against you."),
        (Delegation.Trade, "The trade desk is running itself", "Let the trade desk run itself",
            "Hand the trade desk to your own civil service. Once a month it buys what the country " +
            "is short of first, holds back what it cannot spare, sells a real surplus, and drops " +
            "the instruction again when a good stops being a problem. Everything it does shows up " +
            "in the list above beside your own decisions, and you can take the desk back at any " +
            "time - the instructions it left stay until you change them."),
        (Delegation.Army, "staff.recruit.on", "staff.recruit.off", "staff.recruit.detail"),
        (Delegation.Demobilisation, "staff.release.on", "staff.release.off", "staff.release.detail"),
        (Delegation.Command, "The general staff commands the free army", "Let the general staff command the free army",
            "Hand the formations you have not given orders to the general staff - the one that commands every " +
            "other country's army. At peace it keeps them where a country keeps its army: the capital, the " +
            "largest regions and the borders worth watching. At war it fills the holes in your lines from the " +
            "free reserve, and moves a formation that is starving to ground its supply can reach. It sets the missions of " +
            "your air and missile formations, relieves a general who keeps losing and hires contractors when outnumbered. It never " +
            "touches a front you drew or an order you gave. Take it back whenever you like."),
        (Delegation.Diplomacy, "The foreign ministry runs our relations", "Let the foreign ministry run our relations",
            "Hand day-to-day diplomacy to the foreign ministry: once a week it does what every other " +
            "government does with its neighbours - courts friends, cools towards rivals, asks for and gives " +
            "alliances and guarantees, votes in organisations and asks for aid in need. It never declares a war and never signs a peace; those stay yours."),
        (Delegation.Cabinet, "The cabinet takes decisions", "Let the cabinet take decisions",
            "Hand domestic government to the cabinet: once a month it takes the one decision the computer's own " +
            "governments would take in your place, chooses national ambitions, laws and agendas, answers ordinary events, " +
            "disasters and unrest, and speaks to the nation. War, peace, unions and regions leaving are still asked of you. " +
            "A decision cannot be undone, so this is the switch to think about before you flip it."),
        (Delegation.Navy, "The admiralty commands the navy", "Let the admiralty command the navy",
            "Hand every fleet to the admiralty - the staff that commands every other country's navy. " +
            "At peace it keeps them in port; at war it blockades, raids or escorts by who has the " +
            "stronger fleet, brings a fleet home before its stores run out, lands troops across water, " +
            "and founds and grows the navy to what the military budget and the economy pay for. " +
            "Your own orders still go through, and it takes them over again on its next look. Take it back whenever you like.")
    };

    /// <summary>One portfolio's switch words and description, for a screen that shows that one switch alone.</summary>
    internal static (string Portfolio, string On, string Off, string Tooltip) StaffPortfolio(string portfolio) =>
        System.Array.Find(StaffPortfolios, entry => entry.Portfolio == portfolio);

    internal static int StaffHeight => Platform.PlatformProfile.Current?.IsTouchPrimary == true ? 48 : 34;

    private static string StaffSwitchCaption(Campaign campaign, bool held,
        (string Portfolio, string On, string Off, string Tooltip) item) =>
        Loc.Get(held ? item.On : item.Off) + (Delegation.MayChange(campaign)
            ? "" : "\n" + Loc.Get("This command is disabled in this campaign."));

    internal static string StaffHelp(string portfolio, string tooltip, Campaign campaign = null)
    {
        if (portfolio == Delegation.Budget && HistoricalFinance.UsesMint(campaign)) tooltip = "mint.staff";
        if (portfolio == Delegation.Army && campaign?.Defines.ArmyStaffExpansionWeeks > 0)
            return Loc.Get(tooltip) + "\n" + Loc.Format("staff.peace.reserve",
                System.Math.Min(104, campaign.Defines.ArmyStaffExpansionWeeks));
        var extra = portfolio switch
        {
            Delegation.Budget => "staff.treasury.detail",
            Delegation.Command => "staff.command.detail",
            Delegation.Cabinet or Delegation.Intelligence => "staff.backing.detail",
            _ => ""
        };
        return (extra.Length == 0 ? "" : Loc.Get(extra) + "\n") + Loc.Get(tooltip);
    }

    internal static string StaffNotice(Campaign campaign, bool allHeld)
    {
        if (!Delegation.MayChange(campaign)) return Loc.Get("This command is disabled in this campaign.");
        return allHeld ? "" : Loc.Get("staff.all.detail");
    }

    // A switch can outlive a campaign. Resolve the world when the question
    // mark is pressed, including after Continue or a change of era.
    private System.Func<Campaign> _staffCampaignSource;
    private System.Func<Campaign> StaffCampaignSource => _staffCampaignSource ??= () => _campaign;

    // Reading the explanation is separate from changing the country's orders.
    internal static void AddStaffSwitch(Container parent, CheckButton toggle, string scope, string portfolio, string tooltip,
        System.Func<Campaign> currentCampaign)
    {
        var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var line = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        parent.AddChild(box);
        box.AddChild(line);
        toggle.TooltipText = Ui.Tip(StaffHelp(portfolio, tooltip, currentCampaign()));
        toggle.CustomMinimumSize = new Vector2(0, StaffHeight);
        toggle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        toggle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        line.AddChild(toggle);
        var info = new Button
        {
            Name = scope + "Info_" + portfolio,
            Text = "?",
            CustomMinimumSize = new Vector2(StaffHeight, StaffHeight),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        StyleButton(info, false);
        line.AddChild(info);
        Label note = null;
        info.Pressed += () =>
        {
            var explanation = StaffHelp(portfolio, tooltip, currentCampaign());
            if (note is null)
            {
                note = Title(explanation, 12, Ui.Colour("text.body_soft"));
                note.Name = scope + "Note_" + portfolio;
                box.AddChild(note);
            }
            else { note.Text = explanation; note.Visible = !note.Visible; }
            StyleButton(info, note.Visible);
        };
    }

    private void AddStaffRows(VBoxContainer rows)
    {
        var nation = _campaign?.Player;
        if (nation is null) return;
        rows.AddChild(Title("THE STAFF", 11, Ui.Colour("text.caption")));
        var allHeld = System.Linq.Enumerable.All(StaffPortfolios, entry => Delegation.Holds(nation, entry.Portfolio));
        var readOnly = ObserverUiRules.IsObserving(_campaign, _observerMode) || !Delegation.MayChange(_campaign);
        var notice = StaffNotice(_campaign, allHeld);
        if (notice.Length > 0) rows.AddChild(Title(notice, 12, Ui.Colour("state.warning")));
        var everything = ActionButton(allHeld ? "Take everything back" : "Hand everything to the staff",
            () => SetAllStaffDelegations(!allHeld), 0, StaffHeight);
        everything.Name = "StaffPortfolioToggleAll";
        everything.Disabled = readOnly;
        everything.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        everything.TooltipText = Ui.Tip(Tr("Every portfolio below at once. Each can still be taken back on its own."));
        rows.AddChild(everything);
        foreach (var (portfolio, on, off, tooltip) in StaffPortfolios)
        {
            var held = Delegation.Holds(nation, portfolio);
            var toggle = new CheckButton { Name = "StaffPortfolio_" + portfolio, Text = Tr(held ? on : off), Disabled = readOnly };
            toggle.SetPressedNoSignal(held);
            var captured = portfolio;
            toggle.Toggled += delegated => DelegatePortfolio(captured, delegated);
            AddStaffSwitch(rows, toggle, "StaffPortfolio", portfolio, tooltip, StaffCampaignSource);
        }
    }

    internal void DelegatePortfolio(string portfolio, bool delegated) =>
        SubmitStaffOrders(portfolio, delegated, refreshShell: true);

    private void SetAllStaffDelegations(bool delegated) =>
        SubmitStaffOrders(null, delegated, refreshShell: true);

    private void SubmitStaffOrders(string portfolio, bool delegated, bool refreshShell)
    {
        if (_campaign is null) return;
        if (_campaign.Player is { } player && !ObserverUiRules.IsObserving(_campaign, _observerMode) &&
            Delegation.MayChange(_campaign))
        {
            // The simulation preserves construction when a legacy treasury changes.
            // Send only effective transitions, including in an all-portfolio request.
            foreach (var entry in StaffPortfolios)
                if ((portfolio is null || entry.Portfolio == portfolio) && Delegation.Holds(player, entry.Portfolio) != delegated)
                    _campaign.Commands.Enqueue(new SetDelegationCommand
                    {
                        IssuerId = player.Id, Portfolio = entry.Portfolio, Delegated = delegated
                    });
            _campaign.Commands.ApplyAll(_campaign);
        }
        // A refusal or a pending remote order can leave the model unchanged. Re-read
        // the switches from the actual country even when the previous mask still fits.
        _stateStaffMask = -1;
        if (MapSelectionShowing && !IsNewShellActive) ShowMapSelectionContent();
        if (_selectedFleet is not null && _fleetPanel is { Visible: true }) ShowSelectedFleet();
        if (_stateAffairsLayer is { Visible: true }) RefreshStateAffairs();
        if (_productionLayer is { Visible: true }) RefreshProductionScreen();
        if (_tradeInstructionRows?.IsVisibleInTree() == true) RefreshTradeInstructions();
        if (refreshShell && IsNewShellActive) RefreshNewShell(force: true);
    }
}
