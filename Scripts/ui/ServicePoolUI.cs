using System;
using System.Collections.Generic;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

internal static class ServicePoolText
{
    internal static bool Active(Campaign c, Nation n) =>
        c is not null && n is { Movement: null } && ServicePool.Enabled(c);

    // AvailableNow is the authoritative command-time census. UI reads use the
    // revision-cached preview so a hover or a slider does not rescan all armies.
    internal static float Free(Campaign c, Nation n) =>
        Active(c, n) ? ServicePool.Read(c, n).Available : n.ManpowerReserve;

    internal static string Signed(long people) =>
        (people > 0 ? "+" : people < 0 ? "−" : "") + Fmt.PeopleExact(Math.Abs((double)people));

    internal static string Brief(ServiceSnapshot pool) => Loc.Format("service_pool.tip",
        Fmt.PeopleExact(pool.Available), Fmt.PeopleExact(pool.Eligible), Fmt.PeopleExact(pool.Serving),
        Fmt.PeopleExact(pool.Training), Fmt.PeopleExact(pool.Recovering), Fmt.PeopleExact(pool.Captive));

    internal static string AfterOrder(long free, long required) => required > free
        ? Loc.Format("service_pool.missing", Fmt.PeopleExact(required - free))
        : Loc.Format("service_pool.after", Fmt.PeopleExact(free - required));
}

public partial class DealOrForceGame
{
    // One retained, scrollable page shared by both shells. Keep the order editor intact
    // while reviewing the reserve, including the region, mode, template and batch size.
    private Label _serviceAfter, _serviceConstraint, _servicePending;
    private Button _serviceLaws;
    private VBoxContainer _serviceHistory;
    private readonly Dictionary<string, Label> _serviceValues = new(StringComparer.Ordinal);

    private void BuildServicePage()
    {
        var rows = RecruitmentScroll(_recruitmentPages["service"], "RecruitmentServiceScroll");
        var columns = new GridContainer { Columns = 2, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("h_separation", 14);
        columns.AddThemeConstantOverride("v_separation", 10);
        rows.AddChild(columns);
        void FitColumns()
        {
            var count = rows.Size.X < Ui.Metric("recruitment.service_two_columns", 840f) ? 1 : 2;
            if (columns.Columns != count) columns.Columns = count;
        }
        rows.Resized += FitColumns;
        FitColumns();

        VBoxContainer Document(string title)
        {
            var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            panel.AddThemeStyleboxOverride("panel", WarInsetStyle(16, 12));
            columns.AddChild(panel);
            var body = new VBoxContainer();
            body.AddThemeConstantOverride("separation", 8);
            panel.AddChild(body);
            body.AddChild(Title(title, 20, Ui.Colour("text.bright")));
            return body;
        }

        void Row(VBoxContainer parent, string key, bool highlight = false)
        {
            var row = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.AddThemeConstantOverride("separation", 12);
            parent.AddChild(row);
            var caption = Title(key, 15, Ui.Colour("text.body_soft"));
            caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.AddChild(caption);
            var value = Title("", highlight ? 20 : 16, Ui.Colour(highlight ? "text.accent" : "text.bright"));
            value.Name = "Service_" + key.Replace('.', '_');
            value.HorizontalAlignment = HorizontalAlignment.Right;
            value.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            value.SizeFlagsStretchRatio = .75f;
            value.AddThemeFontOverride("font", Ui.NumberFont);
            row.AddChild(value);
            _serviceValues[key] = value;
        }

        var current = Document("service_pool.pool");
        Row(current, "service_pool.available", true);
        _serviceConstraint = Title("", 14, Ui.Colour("state.warning"));
        _serviceConstraint.Name = "RecruitmentReserveConstraint";
        current.AddChild(_serviceConstraint);
        Row(current, "service_pool.eligible");
        Row(current, "service_pool.serving");
        Row(current, "service_pool.training");
        Row(current, "service_pool.recovering");
        Row(current, "service_pool.captive");
        current.AddChild(Title("service_pool.occupied", 14, Ui.Colour("text.body_soft")));
        Row(current, "service_pool.labour");
        Row(current, "service_pool.ceiling");

        var changes = Document("service_pool.week");
        _servicePending = Title("service_pool.pending", 15, Ui.Colour("text.body_soft"));
        changes.AddChild(_servicePending);
        _serviceHistory = new VBoxContainer { Name = "RecruitmentReserveWeek" };
        _serviceHistory.AddThemeConstantOverride("separation", 8);
        changes.AddChild(_serviceHistory);
        Row(_serviceHistory, "service_pool.change", true);
        Row(_serviceHistory, "service_pool.intake");
        Row(_serviceHistory, "service_pool.other");
        changes.AddChild(Title("service_pool.flow", 14, Ui.Colour("text.body_soft")));
        SectionRule(changes, "Military service");
        Row(changes, "service_pool.headroom");
        Row(changes, "service_pool.estimate");
        Row(changes, "service_pool.limit");
        _serviceLaws = ActionButton("Laws", OpenServiceLaws, 0, 44);
        _serviceLaws.Name = "RecruitmentServiceLaws";
        changes.AddChild(_serviceLaws);
        var army = ActionButton("Land forces", () => ShowRecruitmentPage("army"), 0, 44, true);
        army.Name = "RecruitmentServiceArmy";
        changes.AddChild(army);
        _recruitmentFitDirty = true;
    }

    private void OpenServiceLaws()
    {
        if (_campaign?.FeatureEnabled("laws") != true) return;
        _recruitmentLayer.Hide();
        OpenScreen("Laws");
        if (_policyLayer is not { Visible: true }) return;
        SelectPolicyTab("National");
        if (_policyCategoryButtons.ContainsKey("Military service")) SelectPolicyCategory("Military service");
    }

    private void RefreshServicePage(Nation player, ServiceSnapshot pool)
    {
        if (_serviceHistory is null) BuildServicePage();
        void Value(string key, string text)
        {
            var label = _serviceValues[key];
            if (label.Text != text) label.Text = text;
        }

        Value("service_pool.available", Fmt.PeopleExact(pool.Available));
        Value("service_pool.eligible", Fmt.PeopleExact(pool.Eligible));
        Value("service_pool.serving", Fmt.PeopleExact(pool.Serving));
        Value("service_pool.training", Fmt.PeopleExact(pool.Training));
        Value("service_pool.recovering", Fmt.PeopleExact(pool.Recovering));
        Value("service_pool.captive", Fmt.PeopleExact(pool.Captive));
        Value("service_pool.labour", Fmt.PeopleExact(pool.WorkingAge));
        Value("service_pool.ceiling", Fmt.Percent(pool.CeilingShare));
        Value("service_pool.headroom", Fmt.PeopleExact(pool.Headroom));
        Value("service_pool.estimate", Fmt.PeopleExact(pool.ExpectedIntake));
        Value("service_pool.limit", Fmt.PeopleExact(player.ReinforcementCapacity));

        var registered = (long)Math.Max(0, player.ManpowerReserve);
        _serviceConstraint.Visible = registered > pool.Available || pool.Headroom == 0;
        _serviceConstraint.Text = registered > pool.Available
            ? Loc.Format("service_pool.excess", Fmt.PeopleExact(registered), Fmt.PeopleExact(registered - pool.Available))
            : Loc.Get("service_pool.full");
        _servicePending.Visible = !pool.HasWeek;
        _serviceHistory.Visible = pool.HasWeek;
        if (pool.HasWeek)
        {
            Value("service_pool.change", ServicePoolText.Signed(pool.WeeklyChange));
            Value("service_pool.intake", ServicePoolText.Signed(pool.WeeklyIntake));
            Value("service_pool.other", ServicePoolText.Signed(pool.WeeklyChange - pool.WeeklyIntake));
        }

        var law = ServiceEligibility.Policy(player);
        _serviceLaws.Visible = _campaign.FeatureEnabled("laws") && player.LawsActive;
        if (_serviceLaws.Visible)
            _serviceLaws.Text = law is null ? Tr("Laws") : Tr("Laws") + " · " + Tr(law.Name);
    }
}
