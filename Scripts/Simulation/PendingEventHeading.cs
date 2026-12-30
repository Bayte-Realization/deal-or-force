// SPDX-License-Identifier: GPL-3.0-only
namespace DealOrForce.Simulation;

/// <summary>
/// One open event window and its folded reminder. Some diplomatic requests store
/// a rendered title, not a key. Only remember a request whose own actor and
/// original formatting reproduce the complete title at least once.
/// </summary>
internal sealed class PendingEventHeading
{
    private sealed record Source(PendingCampaignEvent Item, int Recipient, string Original, string Template,
        Nation Actor, string Tag, string Name, string CustomName, bool ExplicitName,
        string FormedNation, string Government, string Ideology);

    private Source _verified;

    internal void Clear() => _verified = null;

    internal string Reminder(Campaign world, PendingCampaignEvent item, string action) =>
        action + "\n" + Read(world, item).ReplaceLineEndings(" ");

    internal string Read(Campaign world, PendingCampaignEvent item)
    {
        var source = Identify(world, item);
        if (source is null)
        {
            Clear();
            return LostLandText.TitleFor(world, item);
        }

        var pattern = Loc.Get(source.Template);
        if (!Loc.Placeholders(pattern).SetEquals([0])) return Loc.Get(item.Title);
        var rendered = Loc.Format(source.Template, source.Actor.DisplayName);
        if (rendered == pattern) return Loc.Get(item.Title);
        if (_verified != source)
            _verified = rendered == item.Title ? source : null;
        return _verified is null ? Loc.Get(item.Title) : rendered;
    }

    private static Source Identify(Campaign world, PendingCampaignEvent item)
    {
        // Fully authored keys, including a mod's translation of a whole sentence,
        // always keep the standard lookup path.
        if (string.IsNullOrEmpty(item.Title) || Loc.Has(item.Title)) return null;
        if (!string.IsNullOrEmpty(item.EraEventId) || item is not { Court: null, Muster: null, Bureau: null }) return null;
        var (key, id) = Request(item.Options);
        if (key is null || id == item.NationId) return null;
        var actor = world.NationById(id);
        if (actor?.Id != id) return null;
        return new Source(item, item.NationId, item.Title, key, actor, actor.Tag, actor.Name,
            actor.CustomName, actor.ExplicitCampaignName, actor.FormedNationId, actor.Government, actor.Ideology);
    }

    private static (string Key, int Id) Request(CampaignEventOption[] choices) => choices switch
    {
        [var yes, var no] when Plain(no) => Proposal(yes, no.Title),
        [{ SecessionChoice: "recognise", Title: "Recognise the new border" } a,
         { SecessionChoice: "dispute", Title: "Refuse to recognise it" } b,
         { SecessionChoice: "fight", Title: "Send the army" } c]
            when SameRebel(a, b, c) => ("{0} has declared independence", a.SecessionTargetId),
        _ => default
    };

    private static bool SameRebel(CampaignEventOption a, CampaignEventOption b, CampaignEventOption c) =>
        a.SecessionTargetId >= 0 && b.SecessionTargetId == a.SecessionTargetId &&
        c.SecessionTargetId == a.SecessionTargetId && NoProposal(a) && NoProposal(b) && NoProposal(c);

    private static bool Plain(CampaignEventOption option) =>
        option is { SecessionTargetId: -1 } && NoProposal(option);

    private static bool NoProposal(CampaignEventOption option) =>
        option is { ShardConsolidateFounderId: -1, CultureUnionFounderId: -1,
            SubjectionRequesterId: -1, IntegrationOverlordId: -1, SeparatePeaceWarId: -1 } &&
        string.IsNullOrEmpty(option.UnionFormableId);

    private static (string Key, int Id) Proposal(CampaignEventOption yes, string refusal)
    {
        if (yes is not { SecessionTargetId: -1, SeparatePeaceWarId: -1, UnionFormableId: "" or null })
            return default;
        return (yes.ShardConsolidateFounderId, yes.CultureUnionFounderId, yes.SubjectionRequesterId,
            yes.IntegrationOverlordId, yes.Title, refusal) switch
        {
            (>= 0, -1, -1, -1, "Agree to national unification", "Remain an independent state") =>
                ("Unification Proposal from {0}", yes.ShardConsolidateFounderId),
            (-1, >= 0, -1, -1, "Become one country", "Remain two countries") =>
                ("{0} proposes one country for one people", yes.CultureUnionFounderId),
            (-1, -1, >= 0, -1, "Take them under our wing", "Decline the request") =>
                ("{0} asks to answer to us", yes.SubjectionRequesterId),
            (-1, -1, -1, >= 0, "Consent to integration", "Keep our own government") =>
                ("{0} proposes to integrate us", yes.IntegrationOverlordId),
            _ => default
        };
    }
}
