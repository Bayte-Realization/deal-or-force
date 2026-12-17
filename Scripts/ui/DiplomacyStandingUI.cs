using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// Where a country stands in the world, on its diplomacy page: everything it is in, at a
/// glance and by flag.
///
/// The page used to answer one question - what is between it and us - and a player who
/// opened Kosovo or Transnistria learned their opinion of us and the balance of power, and
/// nothing of the wars they were fighting, the bloc they were in or who was paying for
/// their army. Those are the facts a foreign ministry reads first. Each kind of tie is a row
/// with a caption above its country chips; a row with nothing in
/// it is not shown, except the wars, where "at peace" is itself the news.
/// </summary>
public partial class DealOrForceGame
{
    // One read per partner while the dossier owns its campaign read lease.
    // These lists live only for this paint. No relation or opinion survives it.
    internal sealed class DiplomacyTies
    {
        internal readonly List<Nation> Others;
        internal readonly List<Nation> DefendedBy = new(), Defends = new(), EmbargoedBy = new(), Embargoes = new();
        internal readonly List<Nation> Unfinished = new();
        internal readonly List<DiplomaticRelation> Standoffs = new(4);

        internal DiplomacyTies(Campaign world, Nation selected)
        {
            Others = new List<Nation>(world.Nations.Count);
            var id = selected.Id;
            foreach (var other in world.Nations)
            {
                if (other.Id == id || other.Population <= 0) continue;
                Others.Add(other);
                var relation = CampaignDiplomacy.Peek(world, id, other.Id, out var awake);
                if (relation is null) continue;
                if (relation.GuaranteedBy(other.Id)) DefendedBy.Add(other);
                if (relation.GuaranteedBy(id)) Defends.Add(other);
                if (relation.EmbargoBy(other.Id)) EmbargoedBy.Add(other);
                if (relation.EmbargoBy(id)) Embargoes.Add(other);
                // Peek is symmetric. Both original claim rows read the same reason.
                if (OpinionSystem.Has(relation, "unfinished_war_claim")) Unfinished.Add(other);

                // Escalation.Hottest reads only awake relations. Keep its threshold,
                // eligibility and tie order, without sorting unrelated countries.
                if (awake && relation.Tension > 25f && relation.TensionStage < (int)TensionStage.War &&
                    selected.Population > 0 && selected.Movement is null && other.Movement is null)
                    IncludeStandoff(relation);
            }
        }

        private void IncludeStandoff(DiplomaticRelation next)
        {
            var rank = 0;
            foreach (var current in Standoffs)
            {
                if (next.Tension > current.Tension ||
                    next.Tension == current.Tension &&
                    (next.A < current.A || next.A == current.A && next.B < current.B)) break;
                rank++;
            }
            if (rank == 4) return;
            if (Standoffs.Count == 4) Standoffs.RemoveAt(3);
            Standoffs.Insert(rank, next);
        }
    }

    private void AddWorldStanding(Nation nation, Func<string, string, Color?, VBoxContainer> field,
        Func<string, int, Color, Label> text, Func<float, float, WarBar> bar)
    {
        var c = _campaign;
        var wars = c.Wars.Where(w => !w.Ended && w.Involves(nation.Id)).ToList();
        var box = field("IN THE WORLD", wars.Count == 0 ? Tr("at peace")
            : Simulation.Loc.Format("{0} war(s)", wars.Count), wars.Count == 0 ? Ui.Colour("text.muted") : Ui.Colour("state.negative"));

        VBoxContainer Row(string caption)
        {
            // A fixed caption column squeezes translated words and long country chips
            // into fragments at 720p. A full-width caption keeps both readable at every scale.
            var row = new VBoxContainer();
            row.AddThemeConstantOverride("separation", 5);
            var label = RowLabel(caption, 11, Ui.Colour("text.caption"), upper: true);
            label.Name = "DiplomacyStandingCaption";
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            label.SizeFlagsVertical = SizeFlags.ShrinkBegin;
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.AddChild(label);
            box.AddChild(row);
            return row;
        }
        void Chips(string caption, IEnumerable<Nation> members, Func<Nation, string> suffix = null)
        {
            if (members is ICollection<Nation> { Count: 0 }) return;
            var list = members.Where(n => n is not null).Distinct().ToList();
            if (list.Count == 0) return;
            var chips = DiplomacyChips(list, "", suffix);
            chips.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            Row(caption).AddChild(chips);
        }
        void Pills(string caption, IEnumerable<(string Text, string Tip)> items)
        {
            var list = items.ToList();
            if (list.Count == 0) return;
            var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            flow.AddThemeConstantOverride("h_separation", 6);
            flow.AddThemeConstantOverride("v_separation", 6);
            foreach (var (words, tip) in list)
            {
                var pill = new PanelContainer { TooltipText = tip.Length > 0 ? Ui.Tip(tip) : "", MouseFilter = MouseFilterEnum.Pass };
                pill.AddThemeStyleboxOverride("panel", WarInsetStyle(8, 3));
                // A pill can carry a whole country name - the crisis chips do - and it was as wide
                // as its text, so the next pill in the row was pushed onto it. It wraps inside a
                // fixed column instead, two lines at most, and the full words stay in the tooltip.
                var pillLabel = text(words, 12, Ui.Colour("text.bright"));
                pillLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                pillLabel.CustomMinimumSize = new Vector2(150, 0);
                pillLabel.MaxLinesVisible = 2;
                pill.AddChild(pillLabel);
                flow.AddChild(pill);
            }
            Row(caption).AddChild(flow);
        }

        // ---- wars: the name, who is on the other side, and how it is going for them.
        foreach (var war in wars)
        {
            var row = Row(war.CivilConflict ? "Civil war" : "At war");
            var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            column.AddThemeConstantOverride("separation", 4);
            row.AddChild(column);
            var head = new HBoxContainer();
            head.AddThemeConstantOverride("separation", 8);
            column.AddChild(head);
            var name = text(WarNames.Of(c, war), 13, Ui.Colour("text.bright"));
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            head.AddChild(name);
            var attacking = war.IsAttacking(nation.Id);
            var score = attacking ? war.WarScore : -war.WarScore;
            var enemies = war.EnemiesOf(nation.Id).Select(id => c.NationById(id)).Where(n => n is not null).ToList();
            var tug = bar(10, 140);
            tug.Name = "DiplomacyStandingScoreBar" + war.Id;
            tug.Tug(Mathf.Clamp(score / WarLedgerBarScale, -1f, 1f), WarSideColour(nation),
                WarSideColour(enemies.FirstOrDefault() ?? nation));
            head.AddChild(tug);
            var figure = text(score.ToString("+0;-0;0"), 12,
                Mathf.Abs(score) < 0.5f ? Ui.Colour("text.muted") : score > 0f ? Ui.Colour("state.positive") : Ui.Colour("state.negative"));
            figure.CustomMinimumSize = new Vector2(36, 0);
            figure.HorizontalAlignment = HorizontalAlignment.Right;
            head.AddChild(figure);
            var warId = war.Id;
            head.AddChild(ActionButton("Open", () => OpenWarPage(warId), 64, 24));
            var against = new HBoxContainer();
            against.AddThemeConstantOverride("separation", 8);
            against.AddChild(text(Tr("against"), 11, Ui.Colour("text.caption")));
            var chips = DiplomacyChips(enemies, "");
            chips.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            against.AddChild(chips);
            column.AddChild(against);
        }

        // ---- the standoffs that could become the next war.
        var ties = new DiplomacyTies(c, nation);
        var standoffs = ties.Standoffs;
        if (standoffs.Count > 0)
        {
            var row = Row("Standoffs");
            var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            flow.AddThemeConstantOverride("h_separation", 6);
            flow.AddThemeConstantOverride("v_separation", 6);
            row.AddChild(flow);
            foreach (var relation in standoffs)
            {
                var other = c.NationById(relation.A == nation.Id ? relation.B : relation.A);
                if (other is null) continue;
                var stage = (TensionStage)relation.TensionStage;
                flow.AddChild(DiplomacyChip(other, "  " + Tr(StageName(stage))));
            }
        }

        // Sponsorships the player is in, and covert operations by or against the player,
        // as sentences. The chip row below keeps everyone else's backers. A sponsorship
        // already said in a sentence is not chipped again.
        var player = c.Player;
        var hybrid = player is null
            ? Array.Empty<HybridWarRow>()
            : HybridWarBrief.Read(c, player, nation);
        var toldSponsorships = new HashSet<int>();
        foreach (var row in hybrid)
            if (row.SponsorshipId > 0) toldSponsorships.Add(row.SponsorshipId);
        if (hybrid.Count > 0)
        {
            var proxy = false;
            foreach (var row in hybrid)
            {
                if (!row.Covert) proxy = true;
                var line = Fixed(text(row.Sentence, 12, Ui.Colour(row.Incoming ? "state.warning" : "text.body")), 120);
                line.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                line.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                line.MouseFilter = MouseFilterEnum.Stop;
                line.TooltipText = Ui.Tip(row.Sentence);
                box.AddChild(line);
            }
            var subjectId = nation.Id;
            var caption = proxy ? "Open the conflicts screen" : "Open covert operations";
            var help = proxy
                ? "Opens the conflicts screen, where a sponsorship is reviewed. Opening it does not start one."
                : "Opens the province card for that country. An operation already under way can be called off there. Opening it does not start one.";
            var open = ActionButton(caption, () => OpenHybridPressure(subjectId), 240, 28);
            open.Name = "HybridWarOpen";
            open.ClipText = true;
            open.TooltipText = Ui.Tip(Tr(help));
            box.AddChild(open);
        }

        // ---- who arms whom.
        var backings = c.Sponsorships.Where(s => !s.Ended && !toldSponsorships.Contains(s.Id)).ToList();
        string Level(Sponsorship s) => "  " + Simulation.Loc.Format("level {0}", s.Level);
        var backers = backings.Where(s => s.ClientId == nation.Id).ToList();
        Chips("Armed by", backers.Select(s => c.NationById(s.SponsorId)),
            n => Level(backers.First(s => s.SponsorId == n.Id)));
        var clients = backings.Where(s => s.SponsorId == nation.Id).ToList();
        Chips("Arms", clients.Select(s => c.NationById(s.ClientId)),
            n => Level(clients.First(s => s.ClientId == n.Id)));

        // ---- the blocs and bonds.
        if (c.FeatureEnabled("organizations"))
            Pills("Organizations", InternationalOrganizations.Memberships(c, nation.Id).Select(o =>
                (InternationalOrganizations.DisplayName(c, o),
                 Simulation.Loc.Format("{0} · {1} members", Tr(InternationalOrganizations.Charter(o.CharterId)?.Name ?? ""), o.Members.Count))));
        Chips("Allies", AllianceSystem.AlliesOf(c, nation));
        if (nation.IsSubject && c.NationById(nation.OverlordId) is { } overlord)
            Chips("Answers to", new[] { overlord }, _ => "  " + Tr(SubjectCatalog.Of(nation.SubjectType)?.Name ?? nation.SubjectType));
        Chips("Subjects", SubjectSystem.SubjectsOf(c, nation));
        Chips("Defended by", ties.DefendedBy);
        Chips("Defends", ties.Defends);
        Chips("Under embargo by", ties.EmbargoedBy);
        Chips("Embargoes", ties.Embargoes);
        Chips("Unfinished claims against", ties.Unfinished);
        Chips("Unfinished claims on us", ties.Unfinished);

        // ---- active war plans (visible to observer or with sufficient intel)
        if (_observerMode || CampaignIntel.PlayerCanInspect(c, nation.Id))
        {
            if (nation.WarPlanTargetId >= 0 && c.NationById(nation.WarPlanTargetId) is { } target)
                Chips("Planning war against", new[] { target }, _ => "  " + Tr("active plan"));
        }

        // ---- land: what it says is its own and others hold, and who says the same of its land.
        if (c.ProvinceMap is not null && nation.Movement is null)
        {
            c.Homelands.TryGetValue(nation.Id, out var homelands);
            var claims = c.States.Where(s => s.NationMapIndex != nation.MapIndex && s.Population > 0 && !s.Unclaimed &&
                                             TerritorialClaims.TitleWithHomelands(nation, s, homelands) != TerritorialTitle.None)
                .Select(s => (Region: s, Holder: c.Nations.Find(n => n.MapIndex == s.NationMapIndex)))
                .Where(x => x.Holder is not null && x.Holder.Id != nation.Id && !x.Holder.AnswersTo(nation.Id))
                .OrderByDescending(x => x.Region.Population).ToList();
            Pills("Claims", claims.Take(6).Select(x => (Simulation.Loc.Format("{0} · {1}", x.Region.DisplayName, x.Holder.Tag),
                Simulation.Loc.Format("Held by {0}", x.Holder.DisplayName)))
                .Concat(claims.Count > 6 ? new[] { (Simulation.Loc.Format("+{0} more", claims.Count - 6), "") } : Array.Empty<(string, string)>()));
            var own = c.States.Where(s => s.NationMapIndex == nation.MapIndex && s.Population > 0).ToList();
            bool ClaimsOurLand(Nation other)
            {
                if (other.Movement is not null || other.AnswersTo(nation.Id) || nation.AnswersTo(other.Id)) return false;
                c.Homelands.TryGetValue(other.Id, out var home);
                foreach (var region in own)
                    if (TerritorialClaims.TitleWithHomelands(other, region, home) != TerritorialTitle.None) return true;
                return false;
            }
            Chips("Claimed by", ties.Others.Where(ClaimsOurLand));
            // Movements with a following inside its borders.
            var ownIds = own.Select(s => s.MapIndex).ToHashSet();
            Chips("Movements inside", c.Nations.Where(m => m.Movement is { Dissolved: false } movement &&
                movement.Support.Any(pair => pair.Value > 0.05f && ownIds.Contains(pair.Key))));
        }
    }

    /// <summary>
    /// The one navigation off the hybrid-war sentences. A sponsorship opens the conflicts
    /// screen. A covert operation opens that country's province card, where an operation
    /// already under way can be called off. Neither path orders a new one.
    /// </summary>
    private void OpenHybridPressure(int subjectId)
    {
        var player = _campaign?.Player;
        var subject = _campaign?.NationById(subjectId);
        if (player is null || subject is null) return;
        var rows = HybridWarBrief.Read(_campaign, player, subject);
        if (rows.Count == 0) return;
        var proxy = false;
        foreach (var row in rows)
            if (!row.Covert) proxy = true;
        if (proxy)
        {
            var wars = new HashSet<int>();
            foreach (var row in rows)
                if (!row.Covert && row.WarId >= 0) wars.Add(row.WarId);
            _conflictPair = -1;
            _conflictWar = wars.Count == 1 ? System.Linq.Enumerable.First(wars) : -1;
            _conflictTab = _conflictWar >= 0 ? 1 : 2;
            CloseDiplomacyScreen();
            OpenScreen("Conflicts");
            return;
        }
        OpenCovertCard(rows[0]);
    }

    private void OpenCovertCard(HybridWarRow row)
    {
        var foreign = _campaign.NationById(row.OtherId);
        if (foreign is null) return;
        ScenarioState region = null;
        if (row.RegionMapIndex >= 0)
        {
            var aimed = _campaign.States.Find(state => state.MapIndex == row.RegionMapIndex);
            if (aimed is not null && aimed.NationMapIndex == foreign.MapIndex) region = aimed;
        }
        region ??= _campaign.StatesOf(foreign).FirstOrDefault();
        var province = region is null ? 0 : FirstProvinceIn(region.MapIndex);
        if (region is not null && province > 0 && _campaign.ProvinceMap is not null)
        {
            CloseDiplomacyScreen();
            var holder = _campaign.Nations.Find(nation => nation.MapIndex == region.NationMapIndex) ?? foreign;
            BuildProvinceCard(new GlobePick(holder, region, province, 0f, 0f), holder, holder, GetViewport().GetMousePosition());
            return;
        }
        SelectDiplomacyNation(foreign);
    }

    private int FirstProvinceIn(int stateMapIndex)
    {
        var map = _campaign?.ProvinceMap;
        if (map?.ProvinceToState is null || stateMapIndex < 0) return 0;
        for (var province = 1; province <= map.ProvinceCount; province++)
            if (map.ProvinceToState[province] == stateMapIndex) return province;
        return 0;
    }
}
