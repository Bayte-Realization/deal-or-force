namespace DealOrForce;

// Installed only during an explicit, synchronous selection in --verify-army-activity-only.
internal sealed class ArmyPickSample
{
    [System.ThreadStatic] internal static ArmyPickSample Current;
    internal bool ReadOk;
    internal ulong PickStart, Checked, Placement, Fleet, Support, Chosen, Selected, Shown, Feedback, Recorded;
    internal ulong Hints, Orders, Stances, Priorities;

    public string SingleDetails(ulong start, ulong sync) =>
        $"dispatch_us={PickStart-start} checks_us={Checked-PickStart} placement_us={Placement-Checked} fleet_us={Fleet-Placement} support_us={Support-Fleet} choose_us={Chosen-Support} " +
        $"globe_dispatch_us={Selected-Chosen-(Markers-MapStart)} show_dispatch_us={Shown-Selected-(PanelEnd-PanelStart)} feedback_us={Feedback-Shown} history_us={Recorded-Feedback} return_us={start+sync-Recorded} " +
        $"hints_us={Hints-Assault} orders_us={Orders-Hints} stances_us={Stances-Orders} priorities_us={Priorities-Stances} planning_us={PanelEnd-Priorities}";
    internal ulong MapStart, Gather, Read, Validate, Commit, Markers;
    internal ulong PanelStart, Header, Readiness, Composition, Roster, Assault, PanelEnd;

    public override string ToString() =>
        $"map_us={Markers-MapStart} gather_us={Gather-MapStart} lock_us={Read-Gather} read_ok={ReadOk} filter_us={Validate-Read} commit_us={Commit-Validate} markers_us={Markers-Commit} " +
        $"panel_us={PanelEnd-PanelStart} header_us={Header-PanelStart} readiness_us={Readiness-Header} composition_us={Composition-Readiness} roster_us={Roster-Composition} assault_us={Assault-Roster} actions_us={PanelEnd-Assault}";
}
