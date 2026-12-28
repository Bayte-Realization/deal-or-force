// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>Public identity only. Reading a flag must never create a relationship,
/// expose a hidden statistic or replace a normal tap with a separate action.</summary>
internal static class DiplomaticBrief
{
    internal const string Marker = "dof_diplomatic_brief";

    internal static string Name(Nation nation) =>
        string.IsNullOrEmpty(nation.Tag) ? nation.DisplayName : $"{nation.DisplayName} ({nation.Tag})";

    internal static string For(Campaign world, Nation subject, Nation target, string context = "")
    {
        if (target is null) return "";
        if (target.Movement is { Landless: true, Dissolved: false }) return Movement(target);
        var title = Name(target);
        if (subject == null || subject.Id == target.Id || world == null)
            return Text(title, context);
        var pair = CampaignDiplomacy.Peek(world, subject.Id, target.Id);
        var detail = string.IsNullOrWhiteSpace(context)
            ? DiplomaticVocabulary.StanceName(pair?.Stance ?? DiplomaticStance.Neutral)
            : context;
        var opinion = (pair?.Opinion ?? 0f).ToString("+0;-0;0");
        return Text(title, $"{detail} · {Loc.Get("Opinion")}{Loc.Colon}{opinion}");
    }

    internal static string Movement(Nation nation) =>
        Text(Name(nation), Loc.Get("Movement") + " · " + Loc.Get("Standing") + " " + Fmt.Percent(nation.Movement.Legitimacy));

    // Older language packs can keep their existing local labels, including
    // charter names supplied by mods, until they add the compact variants.
    private static string LabelFor(string key, string original) =>
        Loc.Get(Loc.IsTranslated(key) && Loc.Has(key) ? key : original);

    internal static string Organization(Campaign world, InternationalOrganization org, bool observing)
    {
        var name = InternationalOrganizations.DisplayName(world, org);
        if (org.Dissolved) return Text(name, Loc.Get("Liquidation estate"));
        var charter = InternationalOrganizations.Charter(org.CharterId);
        if (charter is null) return Text(name, Loc.Get("That organization no longer exists."));
        // Respect custom charter names. Only known names have shorter summaries.
        var purpose = !string.IsNullOrEmpty(org.DoctrineId) && org.DoctrineId == world.Defines.CustomsUnionDoctrine
            ? Loc.Get("Customs union")
            : LabelFor("org.purpose." + charter.Name, charter.Name);
        var details = Loc.Format("{0} · {1} members", purpose, org.Members.Count);
        if (world.Player is { } player && !ObserverUiRules.IsObserving(world, observing))
            details += "\n" + Membership(world, org, player.Id);
        return Text(name, details);
    }

    private static string Membership(Campaign world, InternationalOrganization org, int viewer)
    {
        if (org.Suspended.ContainsKey(viewer)) return LabelFor("Your membership is suspended.", "Your country's seat is suspended; only the assembly can give it back.");
        if (org.Members.Contains(viewer)) return LabelFor("You are a member.", "we are a member");
        var invited = org.Invitations.Contains(viewer);
        if (!invited && org.Motion is { Kind: "admission" } motion && motion.TargetId == viewer)
            return LabelFor("Members are voting on your admission.", "Admission vote");
        // An invitation does not override the membership limit or a war.
        var refusal = InternationalOrganizations.Refusal(world, new OrganizationCommand {
            IssuerId = viewer, OrganizationId = org.Id, Action = invited ? "join" : "request_membership"
        });
        if (refusal.Length > 0) return refusal;
        return invited ? LabelFor("Invited. You can join now.", "Accept membership")
            : LabelFor("You can apply. Members vote.", "Apply for membership");
    }

    internal static string Text(string name, string detail) =>
        Ui.Tip(string.IsNullOrWhiteSpace(detail) ? name : name + "\n" + detail, 43);

    internal static void Attach(Control source, string tip)
    {
        if (!source.HasMeta(Marker)) source.SetMeta(Marker, true);
        if (source.TooltipText != tip) source.TooltipText = tip;
        if (source.AccessibilityName != tip) source.AccessibilityName = tip;
    }

    internal static void Flag(Control flag, string tip)
    {
        Attach(flag, tip);
        flag.MouseFilter = Control.MouseFilterEnum.Pass;
    }

    internal static void WrapTitle(Label label)
    {
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.ClipText = false;
        label.MaxLinesVisible = -1;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
    }
}
