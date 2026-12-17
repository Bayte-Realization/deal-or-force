using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// How a movement's methods move: once a week it closes this share of the distance
    /// between how militant it is and how militant its situation makes it - about two years
    /// to go half the way, so a party does not take up arms over one bad month.
    /// </summary>
    public float MovementMilitancyDrift { get; set; } = 0.0065f;
    /// <summary>Where the stages begin: militant, armed struggle, terror.</summary>
    public float MovementMilitantAt { get; set; } = 0.30f;
    public float MovementArmedAt { get; set; } = 0.50f;
    public float MovementTerrorAt { get; set; } = 0.78f;
}

public enum MovementStage { Civic, Militant, Armed, Terror }

/// <summary>
/// What a movement is prepared to do, and how that changes.
///
/// A movement's traits said once and for ever whether it was a party or an army: the SNP
/// could never take up arms, and an armed wing could never put them down. Movements do
/// both. The IRA went from bombs to ballots and the PKK from ballots to bombs and partly
/// back; a peaceful campaign shut out and beaten on the streets radicalises; a militia
/// that wins legitimacy, money and a hearing sheds its gunmen.
///
/// So each movement carries a militancy, 0 to 1, that its traits only start: a civic party
/// at a tenth, an armed wing at two thirds. Every week it moves towards what the movement's
/// situation argues for - the radicalism of the people who follow it, the crackdowns it has
/// suffered this year, the guns its backers send, against the legitimacy the world gives it
/// and the ground it governs - and the traits pull at it as an identity does, without
/// holding it. Four stages are read off it: a civic campaign, a militant one, an armed
/// struggle that can rise, and terror. Crossing one is news.
/// </summary>
public static class MovementMethods
{
    public static float Initial(MovementDefinition definition)
    {
        if (definition is null) return 0.3f;
        if (definition.Has("civic_independence") || definition.Has("nonviolence") || definition.Has("humanitarian")) return 0.1f;
        if (definition.Has("armed_wing") || definition.Has("tunnel_network")) return 0.68f;
        return definition.CanStageUprising ? 0.55f : 0.25f;
    }

    public static float Of(Nation movement)
    {
        var state = movement?.Movement;
        if (state is null) return 0f;
        // Legacy saves have no value yet. Reading a tooltip or checking eligibility
        // must not initialize simulation state differently on two network peers.
        return state.Militancy < 0f ? Initial(Movements.DefinitionOf(movement)) : state.Militancy;
    }

    private static readonly Defines Defaults = new();

    public static MovementStage StageOf(Campaign c, Nation movement)
    {
        var militancy = Of(movement);
        var d = c?.Defines ?? Defaults;
        return militancy >= d.MovementTerrorAt && !EstateCouncil.BeforeMassPolitics(c) ? MovementStage.Terror
            : militancy >= d.MovementArmedAt ? MovementStage.Armed
            : militancy >= d.MovementMilitantAt ? MovementStage.Militant : MovementStage.Civic;
    }

    /// <summary>Whether it will take up arms now: what its traits allow, or what it has become.</summary>
    public static bool WillRise(Campaign c, Nation movement, MovementDefinition definition) =>
        // A company for hire takes contracts, not territory, however many men it has under arms -
        // unless its definition says outright that it stages uprisings.
        definition is not null && (!definition.Has("for_hire") || definition.CanStageUprising) &&
        StageOf(c, movement) >= MovementStage.Armed &&
        (definition.CanStageUprising || Of(movement) >= (c?.Defines ?? Defaults).MovementArmedAt + 0.1f);

    /// <summary>Whether it campaigns peacefully now, whatever it began as.</summary>
    public static bool Peaceful(Campaign c, Nation movement) => StageOf(c, movement) == MovementStage.Civic;

    /// <summary>What its situation argues for, 0 to 1.</summary>
    public static float Target(Campaign c, Nation movement, MovementDefinition definition)
    {
        var pulls = PullsOf(c, movement, definition);
        return M.Clamp01(0.2f + pulls.Identity * 0.6f
                         + (pulls.Temper - 0.3f) * 0.9f
                         + pulls.Crackdowns * 0.06f
                         + pulls.Listed * 0.015f
                         + pulls.Arms * 0.08f
                         - pulls.Legitimacy * 0.35f
                         - pulls.Ground);
    }

    /// <summary>
    /// The single strongest reason the methods are where they are. An English key.
    /// Reading it does not move the movement.
    /// </summary>
    public static string LoudestPressure(Campaign c, Nation movement)
    {
        var state = movement?.Movement;
        if (c is null || state is null || state.Dissolved) return "";
        var pulls = PullsOf(c, movement, Movements.DefinitionOf(movement));
        var anger = MathF.Abs((pulls.Temper - 0.3f) * 0.9f);
        var crack = pulls.Crackdowns * 0.06f;
        var arms = pulls.Arms * 0.08f;
        var listed = pulls.Listed * 0.015f;
        var standing = pulls.Legitimacy * 0.35f;
        var ground = pulls.Ground;
        var best = anger;
        var cause = (pulls.Temper - 0.3f) >= 0f
            ? "The people who follow it are already angry."
            : "The people who follow it are quiet, and that is pulling it back.";
        void Take(float weight, string sentence)
        {
            if (weight <= best) return;
            best = weight;
            cause = sentence;
        }
        Take(crack, "Crackdowns this year are pushing it toward the gun.");
        Take(arms, "Backers are sending it weapons.");
        Take(listed, "Being listed as terrorists is hardening it.");
        Take(standing, "The world is taking it seriously, and that is pulling it back from the gun.");
        Take(ground, "Ground of its own is pulling it back toward politics.");
        if (best < 0.04f) return "It is still close to the way it began.";
        return cause;
    }

    struct MethodPulls
    {
        public float Temper;
        public float Crackdowns;
        public float Listed;
        public float Arms;
        public float Legitimacy;
        public float Ground;
        public float Identity;
    }

    static MethodPulls PullsOf(
        Campaign c,
        Nation movement,
        MovementDefinition definition,
        Dictionary<int, int> armsByClient = null)
    {
        var state = movement.Movement;
        float weight = 0f, radical = 0f;
        // A region can disappear and return in a different dictionary slot after loading.
        // Match the fingerprint's region order before summing the same float products.
        var count = state.Support.Count;
        (int, float)[] rented = null;
        Span<(int Region, float Share)> rows = count <= 128
            ? stackalloc (int, float)[count]
            : (rented = System.Buffers.ArrayPool<(int, float)>.Shared.Rent(count));
        try
        {
            var used = 0;
            var ordered = true;
            foreach (var (region, support) in state.Support)
            {
                if (support <= 0.01f) continue;
                if (used > 0 && rows[used - 1].Region > region) ordered = false;
                rows[used++] = (region, support);
            }
            rows = rows[..used];
            if (!ordered) rows.Sort();
            foreach (var (region, support) in rows)
            {
                var place = region > 0 ? c.StateByMapIndex(region) : c.States.Find(s => s.MapIndex == region);
                if (place is null) continue;
                weight += support;
                radical += support * place.Radicalism;
            }
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<(int, float)>.Shared.Return(rented);
        }
        var crackdowns = CrackdownsWithinYear(c, state);
        int arms;
        if (armsByClient is not null)
            armsByClient.TryGetValue(movement.Id, out arms);
        else
        {
            arms = 0;
            foreach (var sponsorship in c.Sponsorships)
                if (!sponsorship.Ended && sponsorship.ClientId == movement.Id && sponsorship.Level >= 2)
                    arms++;
        }
        return new MethodPulls
        {
            Temper = weight > 0f ? radical / weight : 0.3f,
            Crackdowns = Math.Min(crackdowns, 4),
            Listed = Math.Min(state.DesignatedBy.Count, 5),
            Arms = arms,
            Legitimacy = state.Legitimacy,
            Ground = state.Landless ? 0f : 0.1f,
            Identity = Initial(definition) - 0.3f
        };
    }

    static float TargetFromPulls(MethodPulls pulls) =>
        M.Clamp01(0.2f + pulls.Identity * 0.6f
                       + (pulls.Temper - 0.3f) * 0.9f
                       + pulls.Crackdowns * 0.06f
                       + pulls.Listed * 0.015f
                       + pulls.Arms * 0.08f
                       - pulls.Legitimacy * 0.35f
                       - pulls.Ground);

    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    /// <summary>The same weekly militancy pass, yielded between movements.</summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        if (c is null || !c.FeatureEnabled("movements") || !c.FeatureEnabled("movement_lifecycle") ||
            c.ElapsedDays % 7 != 5) yield break;
        Dictionary<int, int> armsByClient = null;
        if (c.Sponsorships.Count > 0)
        {
            foreach (var sponsorship in c.Sponsorships)
            {
                if (sponsorship.Ended || sponsorship.Level < 2) continue;
                armsByClient ??= new Dictionary<int, int>();
                armsByClient[sponsorship.ClientId] = armsByClient.GetValueOrDefault(sponsorship.ClientId) + 1;
            }
        }
        armsByClient ??= new Dictionary<int, int>();

        var ticked = 0;
        foreach (var movement in c.Nations)
        {
            var state = movement.Movement;
            if (state is null || state.Dissolved) continue;
            var definition = Movements.DefinitionOf(movement);
            if (definition is null || definition.Has("for_hire") || definition.Has("humanitarian")) continue;
            if (++ticked % 4 == 0 || Campaign.StageOverdue()) yield return 0;
            MovementTraits.Review(c, movement);
            var before = StageOf(c, movement);
            var target = TargetFromPulls(PullsOf(c, movement, definition, armsByClient));
            state.Militancy = M.Clamp01(Of(movement) + (target - Of(movement)) * c.Defines.MovementMilitancyDrift);
            var after = StageOf(c, movement);
            if (after == before) continue;
            var kind = after > before ? "movement_radicalised" : "movement_moderated";
            c.Chronicle.Record(c, kind, movement.Id, subject: Loc.Get(StageName(c, after)));
            state.LastReport = Loc.Format(after > before ? "It has turned to {0}." : "It has turned back to {0}.", Loc.Get(StageName(c, after)).ToLowerInvariant());
            c.MarkStrategicChange();
        }
    }

    /// <summary>
    /// A crackdown on the movement today: remembered on the movement for a year (the chronicle line
    /// is written by the caller). Days older than a year are dropped on the way.
    /// </summary>
    public static void RememberCrackdown(Campaign c, MovementState state)
    {
        if (c is null || state is null) return;
        Forget(state.CrackdownDays, c.ElapsedDays - 365);
        state.CrackdownDays.Add(c.ElapsedDays);
    }

    /// <summary>Crackdowns on the movement in the last 365 days.</summary>
    internal static int CrackdownsWithinYear(Campaign c, MovementState state)
    {
        if (state is null) return 0;
        var year = c.ElapsedDays - 365;
        var count = 0;
        foreach (var day in state.CrackdownDays)
            if (day >= year && day <= c.ElapsedDays) count++;
        return count;
    }

    private static void Forget(List<int> days, int before)
    {
        var old = 0;
        while (old < days.Count && days[old] < before) old++;
        if (old > 0) days.RemoveRange(0, old);
    }

    /// <summary>
    /// A save from before the movements kept their crackdowns: each movement with none remembered
    /// takes the year's crackdown lines the chronicle still holds. A save that kept them is left as
    /// it is (a crackdown in the last year is in both, so an empty list has no line to take).
    /// </summary>
    internal static void RestoreCrackdowns(Campaign campaign)
    {
        if (campaign?.Chronicle is null) return;
        var year = campaign.ElapsedDays - 365;
        HashSet<int> empty = null;
        foreach (var entry in campaign.Chronicle.Entries)
        {
            if (entry is null || entry.Kind != "movement_crackdown" || entry.Day < year || entry.Day > campaign.ElapsedDays) continue;
            if (campaign.NationById(entry.TargetId)?.Movement is not { } state) continue;
            empty ??= new HashSet<int>();
            if (state.CrackdownDays.Count == 0) empty.Add(entry.TargetId);
            if (empty.Contains(entry.TargetId)) state.CrackdownDays.Add(entry.Day);
        }
    }

    public static string StageName(Campaign c, MovementStage stage) =>
        !EstateCouncil.BeforeMassPolitics(c) ? StageName(stage) : stage switch
        {
            MovementStage.Civic => "court.petition",
            MovementStage.Militant => "court.dissent",
            _ => "court.revolt"
        };

    public static string StageName(MovementStage stage) => stage switch
    {
        MovementStage.Civic => "Peaceful campaign",
        MovementStage.Militant => "Militant activism",
        MovementStage.Armed => "Armed struggle",
        _ => "Terror"
    };
}
